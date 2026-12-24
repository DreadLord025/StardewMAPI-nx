using System.Reflection;
using NUnit.Framework;
using StardewMAPI.Nx.Patcher.Cli;

namespace StardewMAPI.Nx.Patcher.Tests;

/// <summary>
/// M5 offline patch-mining tests: attribute TargetMethod/TargetMethods, one-level wrapper propagation,
/// GetType()/field Type patterns, TargetPlatform guards, LINQ Find/loop target discovery,
/// result/argument type compatibility, and TranspilerHost static IMonitor seeding.
/// </summary>
[TestFixture]
public sealed class M5DynamicMiningTests
{
    private static string TargetAssemblyPath => Path.Combine(AppContext.BaseDirectory, "FixtureM5Target.dll");

    private static string ModAssemblyPath => Path.Combine(AppContext.BaseDirectory, "FixtureM5Mod.dll");

    private sealed class ApplyResult : IDisposable
    {
        public required PatchApplicationReport Report { get; init; }

        public required string Workspace { get; init; }

        public required string OutputDirectory { get; init; }

        public required string OutputAssemblyPath { get; init; }

        public void Dispose() => TestPaths.TryDeleteDirectory(Workspace);
    }

    private static ApplyResult ApplyFixture()
    {
        string workspace = TestPaths.CreateTempWorkspace();
        string targetDirectory = Path.Combine(workspace, "target");
        Directory.CreateDirectory(targetDirectory);
        File.Copy(TargetAssemblyPath, Path.Combine(targetDirectory, "FixtureM5Target.dll"));
        string outputDirectory = Path.Combine(workspace, "out");

        var report = new PatchApplier().Apply(new PatchApplyOptions
        {
            ModAssemblyPaths = [ModAssemblyPath],
            TargetDirectories = [targetDirectory],
            OutputDirectory = outputDirectory,
        });

        return new ApplyResult
        {
            Report = report,
            Workspace = workspace,
            OutputDirectory = outputDirectory,
            OutputAssemblyPath = Path.Combine(outputDirectory, "FixtureM5Target.dll"),
        };
    }

    [Test]
    public void Scan_ResolvesTargetMethodsWrappersFieldsGuardsFindAndLoops()
    {
        var scan = new HarmonyScanner().Scan([ModAssemblyPath]);
        var assembly = scan.Assemblies.Single(a => a.AssemblyName == "FixtureM5Mod");
        var patches = assembly.Patches;

        // TargetMethod + TargetMethods (iterator) + Prepare(false) skipped.
        var a1 = patches.Single(p => p.SourceMethod == "Postfix" && p.SourceType.EndsWith("TargetMethodPatch", StringComparison.Ordinal));
        Assert.That(a1.TargetTypeName, Is.EqualTo("FixtureM5Target.AttrTargets"));
        Assert.That(a1.TargetMethodName, Is.EqualTo("A1"));
        Assert.That(a1.TargetParameterTypes, Is.EqualTo(new[] { "System.Int32" }));
        Assert.That(patches.Count(p => p.SourceType.EndsWith("TargetMethodsPatch", StringComparison.Ordinal)), Is.EqualTo(2));
        Assert.That(patches.Any(p => p.SourceType.EndsWith("PrepareFalsePatch", StringComparison.Ordinal)), Is.False);

        // Wrapper propagation through PatchWrapper.ApplyPatch.
        Assert.That(patches.Any(p => p.SourceMethod == "W1Prefix" && p.TargetMethodName == "W1"), Is.True);
        Assert.That(patches.Any(p => p.SourceMethod == "W1Postfix" && p.TargetMethodName == "W1"), Is.True);

        // this.GetType() / RequireMethod<T> inside a public non-sealed BasePatcher subclass.
        Assert.That(patches.Any(p => p.SourceMethod == "PostfixA" && p.TargetTypeName == "FixtureM5Target.PublicTargets"), Is.True);

        // Instance readonly Type field initialized with typeof(...) and this.GetType().
        var fieldPatch = patches.Single(p => p.SourceMethod == "FieldMethodPostfix");
        Assert.That(fieldPatch.TargetTypeName, Is.EqualTo("FixtureM5Target.FieldTargets"));
        Assert.That(fieldPatch.TargetMethodName, Is.EqualTo("FieldMethod"));

        // TargetPlatform guard: Switch (4) takes the non-Android branch.
        Assert.That(patches.Any(p => p.SourceMethod == "OtherPostfix" && p.TargetMethodName == "Other"), Is.True);
        Assert.That(patches.Any(p => p.SourceMethod == "AndroidPostfix"), Is.False);

        // Type.GetMethods(...).ToList().Find(...) / FirstOrDefault(...).
        Assert.That(patches.Any(p => p.SourceMethod == "Postfix" && p.TargetTypeName == "FixtureM5Target.FindTargets" && p.TargetMethodName == "FindMe"), Is.True);

        // AccessTools.AllTypes() and GetAllSubclassTypes loops.
        var loopAll = patches.Where(p => p.SourceMethod == "Postfix" && (p.TargetTypeName == "FixtureM5Target.LoopBase" || p.TargetTypeName == "FixtureM5Target.LoopDerived")).ToList();
        Assert.That(loopAll.Select(p => p.TargetTypeName), Is.EquivalentTo(new[] { "FixtureM5Target.LoopBase", "FixtureM5Target.LoopDerived" }));
        Assert.That(loopAll.All(p => p.TargetMethodName == "Value"), Is.True);

        // Tuple list loop (BetterJunimos registration shape).
        var tuplePatches = patches.Where(p => p.SourceMethod is "Prefix" or "Postfix" && p.TargetTypeName == "FixtureM5Target.TupleTarget" && p.TargetMethodName == "FindMe").ToList();
        Assert.That(tuplePatches, Has.Count.EqualTo(2));
        Assert.That(tuplePatches.Select(p => p.PatchKind), Is.EquivalentTo(new[] { PatchKind.Prefix, PatchKind.Postfix }));

        // Guid guard: subclass helper does not patch the base type itself.
        var subclassPatches = patches.Where(p => p.SourceMethod == "Postfix" && p.TargetTypeName == "FixtureM5Target.LoopDerived").ToList();
        Assert.That(subclassPatches, Has.Count.EqualTo(1));
    }

    [Test]
    public void Apply_AppliesAllPatternsAndRunsPatchedTargets()
    {
        using var fixture = ApplyFixture();
        var report = fixture.Report;
        Assert.That(report.Errors, Is.Empty);
        Assert.That(report.Unsupported.Where(e => e.Patch.PatchKind != PatchKind.Transpiler), Is.Empty);

        string modCopy = Path.Combine(fixture.OutputDirectory, "FixtureM5Mod.dll");
        File.Copy(ModAssemblyPath, modCopy, overwrite: true);
        var loadContext = new TestLoadContext();
        try
        {
            var mod = loadContext.LoadAssembly(modCopy);
            var target = loadContext.LoadAssembly(fixture.OutputAssemblyPath);

            // Attribute TargetMethod / TargetMethods / Prepare(false).
            var attrTargets = target.GetType("FixtureM5Target.AttrTargets", throwOnError: true)!;
            Assert.That(attrTargets.GetMethod("A1")!.Invoke(null, [5]), Is.EqualTo(106));
            Assert.That(attrTargets.GetMethod("B1")!.Invoke(null, null), Is.EqualTo(20));
            Assert.That(attrTargets.GetMethod("B2")!.Invoke(null, [3]), Is.EqualTo(46));
            Assert.That(attrTargets.GetMethod("C1")!.Invoke(null, null), Is.EqualTo(5));

            // Wrapper propagation (target = 3+1 = 4; prefix skips original -> result 0+10 then postfix +20 = 30).
            var wrapperTarget = target.GetType("FixtureM5Target.WrapperTargets", throwOnError: true)!;
            Assert.That(wrapperTarget.GetMethod("W1")!.Invoke(null, [3]), Is.EqualTo(24));

            // Public non-sealed BasePatcher.GetType()/RequireMethod<T>.
            var publicTarget = target.GetType("FixtureM5Target.PublicTargets", throwOnError: true)!;
            Assert.That(publicTarget.GetMethod("MethodA")!.Invoke(null, [1]), Is.EqualTo(8));

            // Instance readonly Type field.
            var fieldTarget = target.GetType("FixtureM5Target.FieldTargets", throwOnError: true)!;
            Assert.That(fieldTarget.GetMethod("FieldMethod")!.Invoke(null, [1]), Is.EqualTo(4));

            // TargetPlatform guard: AndroidOnly untouched, Other patched (+100).
            var guardTarget = target.GetType("FixtureM5Target.GuardTargets", throwOnError: true)!;
            Assert.That(guardTarget.GetMethod("AndroidOnly")!.Invoke(null, [1]), Is.EqualTo(1));
            Assert.That(guardTarget.GetMethod("Other")!.Invoke(null, [1]), Is.EqualTo(101));

            // Find pattern.
            var findTarget = target.GetType("FixtureM5Target.FindTargets", throwOnError: true)!;
            Assert.That(findTarget.GetMethod("FindMe")!.Invoke(Activator.CreateInstance(findTarget), [2]), Is.EqualTo(102));

            // Loop patterns.
            var loopBase = target.GetType("FixtureM5Target.LoopBase", throwOnError: true)!;
            var loopDerived = target.GetType("FixtureM5Target.LoopDerived", throwOnError: true)!;
            Assert.That(loopBase.GetMethod("Value")!.Invoke(Activator.CreateInstance(loopBase), null), Is.EqualTo(1001));
            Assert.That(loopDerived.GetMethod("Value")!.Invoke(Activator.CreateInstance(loopDerived), null), Is.EqualTo(1002));

            // Tuple loop: original 5+5=10 overwrites the void prefix's __result, then postfix +2 = 12.
            var tupleTarget = target.GetType("FixtureM5Target.TupleTarget", throwOnError: true)!;
            Assert.That(tupleTarget.GetMethod("FindMe")!.Invoke(Activator.CreateInstance(tupleTarget), [5]), Is.EqualTo(12));

            // __result base-type compatibility: ref ItemBase __result on RingItem return.
            var ringType = target.GetType("FixtureM5Target.RingItem", throwOnError: true)!;
            var ring = Activator.CreateInstance(ringType)!;
            var combined = ringType.GetMethod("Combine")!.Invoke(ring, [Activator.CreateInstance(ringType)]);
            Assert.That(combined, Is.TypeOf(ringType));
            Assert.That(ringType.GetField("Stack")!.GetValue(combined), Is.EqualTo(77));

            // ref object __result on ColoredObject return.
            var colorTarget = target.GetType("FixtureM5Target.ColorTarget", throwOnError: true)!;
            var created = colorTarget.GetMethod("Create")!.Invoke(null, null);
            Assert.That(created!.GetType().FullName, Is.EqualTo("FixtureM5Target.ColorObject"));
            Assert.That(created.GetType().GetField("Stack")!.GetValue(created), Is.EqualTo(42));

            // By-value patch parameter bound to a target out parameter.
            var outTargets = target.GetType("FixtureM5Target.OutTargets", throwOnError: true)!;
            object?[] args = [null];
            Assert.That(outTargets.GetMethod("TrySet")!.Invoke(null, args), Is.True);
            var compat = mod.GetType("FixtureM5Mod.CompatPatches", throwOnError: true)!;
            Assert.That(compat.GetField("Captured")!.GetValue(null), Is.EqualTo(5));
        }
        finally
        {
            loadContext.Unload();
        }
    }

    [Test]
    public void TranspilerHost_SeedsNullStaticMonitor()
    {
        string workspace = TestPaths.CreateTempWorkspace();
        try
        {
            string targetDirectory = Path.Combine(workspace, "target");
            Directory.CreateDirectory(targetDirectory);
            string targetPath = Path.Combine(AppContext.BaseDirectory, "FixtureMonitorTarget.dll");
            string modPath = Path.Combine(AppContext.BaseDirectory, "FixtureMonitorMod.dll");
            File.Copy(targetPath, Path.Combine(targetDirectory, "FixtureMonitorTarget.dll"));
            string outputDirectory = Path.Combine(workspace, "out");

            var report = new PatchApplier().Apply(new PatchApplyOptions
            {
                ModAssemblyPaths = [modPath],
                TargetDirectories = [targetDirectory],
                OutputDirectory = outputDirectory,
                EnableTranspilers = true,
                TranspilerTimeoutSeconds = 30,
            });

            Assert.That(report.Errors, Is.Empty);
            Assert.That(report.Unsupported, Is.Empty, string.Join("; ", report.Unsupported.Select(e => e.Reason)));
            Assert.That(report.Applied.Any(e => e.Patch.SourceType == "FixtureMonitorMod.MonitorLoggingPatch"), Is.True);
        }
        finally
        {
            TestPaths.TryDeleteDirectory(workspace);
        }
    }

    [Test]
    public void HarmonyPlanRegistry_NormalizesGenericTargetNames()
    {
        StardewModdingAPI.Hosting.HarmonyPlanRegistry.Reset();
        try
        {
            StardewModdingAPI.Hosting.HarmonyPlanRegistry.Load([
                new StardewModdingAPI.Hosting.HarmonyPatchPlanEntry
                {
                    ModId = "M5",
                    Owner = "M5",
                    Target = "FixtureM5Target.WrapperTargets::W1(System.Nullable`1<System.Int32>)",
                    Kind = StardewModdingAPI.Hosting.HarmonyPatchKind.Prefix,
                    PatchMethod = "FixtureM5Mod.WrapperPatches:W1Prefix",
                    Status = StardewModdingAPI.Hosting.HarmonyPatchStatus.Applied,
                },
            ]);

            Assert.That(
                StardewModdingAPI.Hosting.HarmonyPlanRegistry.CheckRuntimePatch(
                    "M5",
                    "FixtureM5Target.WrapperTargets::W1(System.Nullable`1<System.Int32>)",
                    StardewModdingAPI.Hosting.HarmonyPatchKind.Prefix),
                Is.EqualTo(StardewModdingAPI.Hosting.HarmonyRuntimePatchResult.AlreadyApplied));
        }
        finally
        {
            StardewModdingAPI.Hosting.HarmonyPlanRegistry.Reset();
        }
    }
}
