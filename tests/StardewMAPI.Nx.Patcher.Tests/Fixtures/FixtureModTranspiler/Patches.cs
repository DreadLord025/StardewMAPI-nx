using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection.Emit;
using FixtureTargetTranspiler;
using HarmonyLib;

namespace FixtureModTranspiler;

// Supported: linear instruction replacement (ldc.i4.3 -> ldc.i4 7) in Scale (static target).
[HarmonyPatch(typeof(TranspilerTargets), nameof(TranspilerTargets.Scale))]
public static class LinearReplacePatch
{
    [HarmonyTranspiler]
    public static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
    {
        foreach (CodeInstruction instruction in instructions)
        {
            if (instruction.opcode == OpCodes.Ldc_I4_3)
            {
                yield return new CodeInstruction(OpCodes.Ldc_I4, 7);
                continue;
            }

            yield return instruction;
        }
    }
}

// Supported: transpiler + postfix on the same target (transpiler rewrites IL, then the postfix is injected).
[HarmonyPatch(typeof(TranspilerTargets), nameof(TranspilerTargets.Scale))]
public static class ScalePostfixPatch
{
    [HarmonyPostfix]
    public static void Postfix(ref int __result)
    {
        __result += 1000;
    }
}

// Supported: CodeMatcher insertion of a constant add before ret on an instance target (Add).
[HarmonyPatch(typeof(TranspilerTargets), nameof(TranspilerTargets.Add))]
public static class CodeMatcherInsertPatch
{
    [HarmonyTranspiler]
    public static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions, ILGenerator generator)
    {
        return new CodeMatcher(instructions, generator)
            .MatchEndForward(new CodeMatch(OpCodes.Ret))
            .Insert(new CodeInstruction(OpCodes.Ldc_I4, 5), new CodeInstruction(OpCodes.Add))
            .Instructions();
    }
}

// Supported: ILGenerator.DefineLabel + DeclareLocal + short branch + new ret inserted ahead of the original body.
// AddWithBranch(a, b) becomes: if (a >= 50) return a * 7; <original body>.
[HarmonyPatch(typeof(TranspilerTargets), nameof(TranspilerTargets.AddWithBranch))]
public static class LabelAndLocalPatch
{
    [HarmonyTranspiler]
    public static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions, ILGenerator generator)
    {
        Label skip = generator.DefineLabel();
        LocalBuilder local = generator.DeclareLocal(typeof(int));
        var injected = new List<CodeInstruction>
        {
            new(OpCodes.Ldarg_1),
            new(OpCodes.Stloc, local),
            new(OpCodes.Ldloc, local),
            new(OpCodes.Ldc_I4_S, (sbyte)50),
            new(OpCodes.Blt_S, skip),
            new(OpCodes.Ldarg_1),
            new(OpCodes.Ldc_I4, 7),
            new(OpCodes.Mul),
            new(OpCodes.Ret),
            new CodeInstruction(OpCodes.Nop) { labels = { skip } },
        };
        return injected.Concat(instructions);
    }
}

// Supported: chained transpilers on Chain. High priority inserts `+ 10`; low priority rewrites 10 -> 20.
[HarmonyPatch(typeof(TranspilerTargets), nameof(TranspilerTargets.Chain))]
public static class ChainFirstPatch
{
    [HarmonyPriority(600)]
    [HarmonyTranspiler]
    public static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
    {
        var list = instructions.ToList();
        int ret = list.FindIndex(instruction => instruction.opcode == OpCodes.Ret);
        list.InsertRange(ret, new[] { new CodeInstruction(OpCodes.Ldc_I4, 10), new CodeInstruction(OpCodes.Add) });
        return list;
    }
}

[HarmonyPatch(typeof(TranspilerTargets), nameof(TranspilerTargets.Chain))]
public static class ChainSecondPatch
{
    [HarmonyPriority(300)]
    [HarmonyTranspiler]
    public static IEnumerable<CodeInstruction> Transpiler(List<CodeInstruction> instructions)
    {
        foreach (CodeInstruction instruction in instructions)
        {
            if (instruction.opcode == OpCodes.Ldc_I4 && instruction.operand is int value && value == 10)
            {
                instruction.operand = 20;
            }
        }

        return instructions;
    }
}

// Supported: transpiler preserving an original try/finally region; appends `+ 100` before ret.
[HarmonyPatch(typeof(TranspilerTargets), nameof(TranspilerTargets.WithTryFinally))]
public static class PreserveBlocksPatch
{
    [HarmonyTranspiler]
    public static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions, ILGenerator generator)
    {
        return new CodeMatcher(instructions, generator)
            .MatchEndForward(new CodeMatch(OpCodes.Ret))
            .Insert(new CodeInstruction(OpCodes.Ldc_I4, 100), new CodeInstruction(OpCodes.Add))
            .Instructions();
    }
}

// Supported: CodeInstruction.Call(Type, name) resolved through AccessTools on the host.
// UseHelper(value) = value + 1 becomes value + Twice(...) style: call Twice on the loaded argument.
[HarmonyPatch(typeof(TranspilerTargets), nameof(TranspilerTargets.UseHelper))]
public static class HelperCallPatch
{
    [HarmonyTranspiler]
    public static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions, ILGenerator generator)
    {
        return new CodeMatcher(instructions, generator)
            .MatchStartForward(new CodeMatch(OpCodes.Ldc_I4_1))
            .Insert(new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(TranspilerHelpers), nameof(TranspilerHelpers.Twice))))
            .Instructions();
    }
}

// Supported: static field operand emitted through CodeInstruction.LoadField.
[HarmonyPatch(typeof(TranspilerTargets), nameof(TranspilerTargets.AddBonus))]
public static class FieldOperandPatch
{
    [HarmonyTranspiler]
    public static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions, ILGenerator generator)
    {
        return new CodeMatcher(instructions, generator)
            .MatchEndForward(new CodeMatch(OpCodes.Ret))
            .Insert(CodeInstruction.LoadField(typeof(TranspilerHelpers), nameof(TranspilerHelpers.Bonus)), new CodeInstruction(OpCodes.Add))
            .Instructions();
    }
}

// Supported: generic instance type operand (List<int>.get_Count): callvirt -> call.
[HarmonyPatch(typeof(TranspilerTargets), nameof(TranspilerTargets.CountOf))]
public static class GenericOperandPatch
{
    [HarmonyTranspiler]
    public static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions, ILGenerator generator)
    {
        return new CodeMatcher(instructions, generator)
            .MatchStartForward(new CodeMatch(OpCodes.Callvirt))
            .SetOpcodeAndAdvance(OpCodes.Call)
            .Instructions();
    }
}

// Supported: a transpiler returning null leaves the previous instruction list unchanged (Harmony semantics).
[HarmonyPatch(typeof(TranspilerTargets), nameof(TranspilerTargets.NullTranspilerTarget))]
public static class NullReturnPatch
{
    [HarmonyTranspiler]
    public static IEnumerable<CodeInstruction>? Transpiler(IEnumerable<CodeInstruction> instructions) => null;
}

// Unsupported (worker error): a throwing transpiler fails the chain and is reported; the prefix below still applies.
[HarmonyPatch(typeof(TranspilerTargets), nameof(TranspilerTargets.ThrowMe))]
public static class ThrowingTranspilerPatch
{
    [HarmonyTranspiler]
    public static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
    {
        throw new InvalidOperationException("transpiler-boom");
    }
}

[HarmonyPatch(typeof(TranspilerTargets), nameof(TranspilerTargets.ThrowMe))]
public static class ThrowMePrefixPatch
{
    [HarmonyPrefix]
    public static bool Prefix(ref int __result, int value)
    {
        __result = value + 1000;
        return false;
    }
}

// Unsupported: parameter type is not a Harmony transpiler parameter.
[HarmonyPatch(typeof(TranspilerTargets), nameof(TranspilerTargets.BadParameterTarget))]
public static class BadParameterTranspilerPatch
{
    [HarmonyTranspiler]
    public static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions, Harmony harmony) => instructions;
}

// Unsupported: malformed exception block output (handler block without an open try block).
[HarmonyPatch(typeof(TranspilerTargets), nameof(TranspilerTargets.MalformedBlockTarget))]
public static class MalformedBlockTranspilerPatch
{
    [HarmonyTranspiler]
    public static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
    {
        var list = instructions.ToList();
        list.Insert(0, new CodeInstruction(OpCodes.Nop)
        {
            blocks = { new ExceptionBlock(ExceptionBlockType.BeginCatchBlock, typeof(Exception)) },
        });
        return list;
    }
}

// Unsupported: branch to a label that is not attached to any instruction.
[HarmonyPatch(typeof(TranspilerTargets), nameof(TranspilerTargets.UndefinedLabelTarget))]
public static class UndefinedLabelTranspilerPatch
{
    [HarmonyTranspiler]
    public static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions, ILGenerator generator)
    {
        Label dangling = generator.DefineLabel();
        var list = instructions.ToList();
        int ret = list.FindIndex(instruction => instruction.opcode == OpCodes.Ret);
        list.Insert(ret, new CodeInstruction(OpCodes.Br, dangling));
        return list;
    }
}

// Unsupported (worker timeout): hangs only when FIXTURE_MOD_TRANSPILER_HANG=1, so the dedicated timeout
// test can force a runaway transpiler without slowing down the other transpiler tests (where it is a
// plain identity transpiler and applies as a no-op).
[HarmonyPatch(typeof(TranspilerTargets), nameof(TranspilerTargets.HangTarget))]
public static class HangingTranspilerPatch
{
    [HarmonyTranspiler]
    public static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
    {
        if (File.Exists(Path.Combine(Path.GetTempPath(), "StardewMAPI.Nx.Patcher.Tests", "hang-transpiler.flag")))
        {
            while (true)
            {
                System.Threading.Thread.Sleep(100);
            }
        }

        return instructions;
    }
}

// Unsupported: a captured closure lowers to a DynamicMethod, which cannot be represented as static IL.
// (Harmony 2.3.3's CallClosure with a captured target itself fails inside MonoMod's CecilILGenerator on
// the host, so this fixture emits the resulting DynamicMethod operand directly to exercise the worker's
// dynamic-method rejection with a clear reason.)
[HarmonyPatch(typeof(TranspilerTargets), nameof(TranspilerTargets.ClosureTarget))]
public static class CapturedClosureTranspilerPatch
{
    [HarmonyTranspiler]
    public static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
    {
        var dynamicMethod = new DynamicMethod("CapturedClosure", typeof(int), new[] { typeof(int) }, typeof(TranspilerTargets).Module, skipVisibility: true);
        ILGenerator il = dynamicMethod.GetILGenerator();
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldc_I4, 5);
        il.Emit(OpCodes.Add);
        il.Emit(OpCodes.Ret);
        var list = instructions.ToList();
        int ret = list.FindIndex(instruction => instruction.opcode == OpCodes.Ret);
        list.InsertRange(ret, new[]
        {
            new CodeInstruction(OpCodes.Ldc_I4, 10),
            new CodeInstruction(OpCodes.Call, dynamicMethod),
            new CodeInstruction(OpCodes.Add),
        });
        return list;
    }
}
