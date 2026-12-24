using System.Collections.Generic;
using System.Reflection;
using FixtureM5Target;
using HarmonyLib;

namespace StardewModdingAPI
{
    // Minimal stand-in so the evaluator's Switch TargetPlatform folding can be exercised offline.
    public static class Constants
    {
        public static int TargetPlatform => 3;
    }
}

namespace FixtureM5Mod
{
    [HarmonyPatch]
    public static class TargetMethodPatch
    {
        public static bool Prepare() => true;

        public static void Cleanup()
        {
        }

        internal static MethodInfo TargetMethod() =>
            AccessTools.Method(typeof(AttrTargets), nameof(AttrTargets.A1), new[] { typeof(int) });

        [HarmonyPostfix]
        public static void Postfix(ref int __result)
        {
            __result += 100;
        }
    }

    [HarmonyPatch]
    public static class TargetMethodsPatch
    {
        private static IEnumerable<MethodBase> TargetMethods()
        {
            yield return AccessTools.Method(typeof(AttrTargets), nameof(AttrTargets.B1));
            yield return AccessTools.Method(typeof(AttrTargets), nameof(AttrTargets.B2), new[] { typeof(int) });
        }

        [HarmonyPostfix]
        public static void Postfix(ref int __result)
        {
            __result *= 2;
        }
    }

    [HarmonyPatch]
    public static class PrepareFalsePatch
    {
        public static bool Prepare() => false;

        internal static MethodInfo TargetMethod() => AccessTools.Method(typeof(AttrTargets), nameof(AttrTargets.C1));

        [HarmonyPostfix]
        public static void Postfix(ref int __result)
        {
            __result = -999;
        }
    }

    public static class WrapperPatches
    {
        public static void W1Prefix(ref int __result) => __result += 10;

        public static void W1Postfix(ref int __result) => __result += 20;
    }

    public static class PatchWrapper
    {
        private static readonly Harmony SharedHarmony = new("FixtureM5.Wrapper");

        public static void ApplyPatch(MethodBase target, HarmonyMethod? prefix = null, HarmonyMethod? postfix = null)
        {
            SharedHarmony.Patch(target, prefix, postfix);
        }
    }

    public static class WrapperCaller
    {
        public static void Apply()
        {
            PatchWrapper.ApplyPatch(
                AccessTools.Method(typeof(WrapperTargets), nameof(WrapperTargets.W1))!,
                new HarmonyMethod(typeof(WrapperPatches), nameof(WrapperPatches.W1Prefix)),
                new HarmonyMethod(typeof(WrapperPatches), nameof(WrapperPatches.W1Postfix)));
        }
    }

    public class BasePatcherLike
    {
        protected HarmonyMethod GetHarmonyMethod(string name) =>
            new(AccessTools.Method(GetType(), name));

        protected MethodInfo RequireMethod<T>(string name) =>
            AccessTools.Method(typeof(T), name)!;
    }

    public class PublicPatcherLike : BasePatcherLike
    {
        private static readonly Harmony SharedHarmony = new("FixtureM5.Public");

        public static void PostfixA(ref int __result) => __result += 7;

        public void Apply()
        {
            SharedHarmony.Patch(
                RequireMethod<PublicTargets>(nameof(PublicTargets.MethodA)),
                postfix: GetHarmonyMethod(nameof(PostfixA)));
        }
    }

    public class FieldTargetPatcher
    {
        private readonly Type _target = typeof(FieldTargets);

        private static readonly Harmony SharedHarmony = new("FixtureM5.Field");

        public static void FieldMethodPostfix(ref int __result) => __result += 3;

        public void Apply()
        {
            SharedHarmony.Patch(
                AccessTools.Method(_target, nameof(FieldTargets.FieldMethod))!,
                postfix: new HarmonyMethod(GetType(), nameof(FieldMethodPostfix)));
        }
    }

    public static class GuardPatches
    {
        public static void AndroidPostfix(ref int __result) => __result += 1000;

        public static void OtherPostfix(ref int __result) => __result += 100;
    }

    public static class GuardedPatch
    {
        private static readonly Harmony SharedHarmony = new("FixtureM5.Guard");

        public static void Apply()
        {
            if (StardewModdingAPI.Constants.TargetPlatform == 0)
            {
                SharedHarmony.Patch(
                    AccessTools.Method(typeof(GuardTargets), nameof(GuardTargets.AndroidOnly))!,
                    postfix: new HarmonyMethod(typeof(GuardPatches), nameof(GuardPatches.AndroidPostfix)));
            }
            else
            {
                SharedHarmony.Patch(
                    AccessTools.Method(typeof(GuardTargets), nameof(GuardTargets.Other))!,
                    postfix: new HarmonyMethod(typeof(GuardPatches), nameof(GuardPatches.OtherPostfix)));
            }
        }
    }

    public static class FindPatches
    {
        public static void Postfix(ref int __result) => __result += 100;
    }

    public static class FindPatch
    {
        private static readonly Harmony SharedHarmony = new("FixtureM5.Find");

        public static void Apply()
        {
            var target = typeof(FindTargets).GetMethods(BindingFlags.Instance | BindingFlags.Public).ToList()
                .Find(m => m.Name == nameof(FindTargets.FindMe));
            var postfix = typeof(FindPatches).GetMethods(BindingFlags.Static | BindingFlags.Public)
                .FirstOrDefault(m => m.Name == nameof(FindPatches.Postfix));
            if (target != null)
            {
                SharedHarmony.Patch(target, null, postfix == null ? null : new HarmonyMethod(postfix));
            }
        }
    }

    public static class LoopPatches
    {
        public static void Postfix(ref int __result) => __result += 1000;
    }

    public static class LoopAllTypesPatch
    {
        private static readonly Harmony SharedHarmony = new("FixtureM5.LoopAll");

        public static void Apply()
        {
            foreach (Type t in AccessTools.AllTypes())
            {
                if (typeof(LoopBase).IsAssignableFrom(t))
                {
                    MethodInfo? m = AccessTools.Method(t, nameof(LoopBase.Value), null, null);
                    if (m != null)
                    {
                        SharedHarmony.Patch(m, null, new HarmonyMethod(typeof(LoopPatches), nameof(LoopPatches.Postfix)));
                    }
                }
            }
        }
    }

    public static class LoopSubclassPatch
    {
        private static readonly Harmony SharedHarmony = new("FixtureM5.LoopSub");

        private static IEnumerable<Type> GetAllSubclassTypes(Type baseClass)
        {
            var list = new List<Type>();
            foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
            {
                foreach (var type in assembly.GetTypes())
                {
                    if (type.IsSubclassOf(baseClass))
                    {
                        list.Add(type);
                    }
                }
            }

            return list;
        }

        public static void Apply()
        {
            foreach (Type t in GetAllSubclassTypes(typeof(LoopBase)))
            {
                MethodInfo? m = AccessTools.Method(t, nameof(LoopBase.Value), null, null);
                if (m != null)
                {
                    SharedHarmony.Patch(m, null, new HarmonyMethod(typeof(LoopPatches), nameof(LoopPatches.Postfix)));
                }
            }
        }
    }

    public static class TuplePatches
    {
        public static void Prefix(ref int __result) => __result += 1;

        public static void Postfix(ref int __result) => __result += 2;
    }

    public static class TupleLoopPatch
    {
        private static readonly Harmony SharedHarmony = new("FixtureM5.Tuple");

        private static void AddTuple(IList<Tuple<string, Type, Type>> list, string methodName, Type targetType, Type patchType)
        {
            list.Add(new Tuple<string, Type, Type>(methodName, targetType, patchType));
        }

        public static void Apply()
        {
            var list = new List<Tuple<string, Type, Type>>();
            var targetType = typeof(TupleTarget);
            AddTuple(list, nameof(TupleTarget.FindMe), targetType, typeof(TuplePatches));
            foreach (var replacement in list)
            {
                var target = replacement.Item2.GetMethods(BindingFlags.Instance | BindingFlags.Public).ToList()
                    .Find(m => m.Name == replacement.Item1);
                var prefix = replacement.Item3.GetMethods(BindingFlags.Static | BindingFlags.Public)
                    .FirstOrDefault(m => m.Name == "Prefix");
                var postfix = replacement.Item3.GetMethods(BindingFlags.Static | BindingFlags.Public)
                    .FirstOrDefault(m => m.Name == "Postfix");
                if (target == null)
                {
                    continue;
                }

                SharedHarmony.Patch(
                    target,
                    prefix == null ? null : new HarmonyMethod(prefix),
                    postfix == null ? null : new HarmonyMethod(postfix));
            }
        }
    }

    public static class CompatPatches
    {
        public static int Captured = -1;

        public static bool CombinePrefix(ref ItemBase __result)
        {
            __result = new RingItem { Stack = 77 };
            return false;
        }

        public static void CreatePostfix(ref object __result)
        {
            if (__result is ColorObject color)
            {
                color.Stack = 42;
            }
        }

        public static void TrySetPostfix(ColorObject? colored)
        {
            Captured = colored?.Stack ?? -1;
        }

        public static void Apply()
        {
            var harmony = new Harmony("FixtureM5.Compat");
            harmony.Patch(
                AccessTools.Method(typeof(RingItem), nameof(RingItem.Combine))!,
                prefix: new HarmonyMethod(typeof(CompatPatches), nameof(CombinePrefix)));
            harmony.Patch(
                AccessTools.Method(typeof(ColorTarget), nameof(ColorTarget.Create))!,
                postfix: new HarmonyMethod(typeof(CompatPatches), nameof(CreatePostfix)));
            harmony.Patch(
                AccessTools.Method(typeof(OutTargets), nameof(OutTargets.TrySet))!,
                postfix: new HarmonyMethod(typeof(CompatPatches), nameof(TrySetPostfix)));
        }
    }
}
