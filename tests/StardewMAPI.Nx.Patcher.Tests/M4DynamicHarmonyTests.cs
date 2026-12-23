using System.Reflection;
using NUnit.Framework;

namespace StardewMAPI.Nx.Patcher.Tests;

/// <summary>
/// Tests for the M4 static site evaluator: dynamic Harmony.Patch / PatchProcessor.Patch call sites are resolved to
/// concrete plan entries with discovery "dynamic" when their target/HarmonyMethod/owner arguments are statically
/// provable, applied like attribute patches, and left unsupported (with a reason) when they are not.
/// </summary>
[TestFixture]
public sealed class M4DynamicHarmonyTests
{
    private static string TargetAssemblyPath => Path.Combine(AppContext.BaseDirectory, "FixtureTarget.dll");

    private static string ModAssemblyPath => Path.Combine(AppContext.BaseDirectory, "FixtureM4Mod.dll");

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
        File.Copy(TargetAssemblyPath, Path.Combine(targetDirectory, "FixtureTarget.dll"));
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
            OutputAssemblyPath = Path.Combine(outputDirectory, "FixtureTarget.dll"),
        };
    }

    [Test]
    public void Scan_ResolvesStaticSitesAndKeepsUnresolvableSitesUnsupported()
    {
        var scan = new HarmonyScanner().Scan([ModAssemblyPath]);
        var assembly = scan.Assemblies.Single(a => a.AssemblyName == "FixtureM4Mod");

        Assert.That(assembly.Patches, Has.Count.EqualTo(10));
        Assert.That(assembly.Patches.All(p => p.Discovery == "dynamic"), Is.True);
        Assert.That(assembly.Patches.All(p => !p.HasRoleAttribute), Is.True);

        // 8 resolved call sites (7 Harmony.Patch + 1 PatchProcessor.Patch), 4 unresolved Patch sites.
        Assert.That(assembly.DynamicCalls, Has.Count.EqualTo(12));
        Assert.That(assembly.DynamicCalls.Count(c => c.Resolved), Is.EqualTo(8));
        Assert.That(assembly.DynamicCalls.Count(c => c.Supported), Is.EqualTo(7));
        Assert.That(assembly.DynamicCalls.Count(c => !c.Resolved), Is.EqualTo(4));
        Assert.That(assembly.DynamicCalls.All(c => c.Reason.Length > 0), Is.True);
        Assert.That(assembly.DynamicCalls.Any(c => c.Api == "PatchProcessor.Patch" && c.Resolved), Is.True);

        var unresolved = assembly.DynamicCalls.Where(c => !c.Resolved).ToList();
        Assert.That(unresolved.All(c => c.Api == "Patch"), Is.True);
        Assert.That(unresolved.Any(c => c.Reason.Contains("array element", StringComparison.Ordinal) || c.Reason.Contains("statically resolved", StringComparison.Ordinal)), Is.True);
        Assert.That(unresolved.Any(c => c.Reason.Contains("differs across branches", StringComparison.Ordinal)), Is.True);
        Assert.That(unresolved.Any(c => c.Reason.Contains("GetEnvironmentVariable", StringComparison.Ordinal)), Is.True);

        var mixed = assembly.DynamicCalls.Single(c => c.Resolved && !c.Supported);
        Assert.That(mixed.ResolvedTarget, Does.Contain("MixedTarget"));
        Assert.That(mixed.Reason, Does.Contain("transpiler"));

        var doublePrefix = assembly.Patches.Single(p => p.SourceMethod == "DoublePrefix");
        Assert.That(doublePrefix.TargetTypeName, Is.EqualTo("FixtureTarget.DynamicTargets"));
        Assert.That(doublePrefix.TargetMethodName, Is.EqualTo("Double"));
        Assert.That(doublePrefix.TargetParameterTypes, Is.EqualTo(new[] { "System.Int32" }));
        Assert.That(doublePrefix.TargetParameterTypesSpecified, Is.True);
        Assert.That(doublePrefix.Priority, Is.EqualTo(250));
        Assert.That(doublePrefix.Before, Is.EqualTo(new[] { "FixtureM4.Before" }));
        Assert.That(doublePrefix.After, Is.EqualTo(new[] { "FixtureM4.After" }));

        var priorityPostfix = assembly.Patches.Single(p => p.SourceMethod == "PriorityPostfix");
        Assert.That(priorityPostfix.Priority, Is.EqualTo(350));
        Assert.That(priorityPostfix.Before, Is.EqualTo(new[] { "FixtureM4.PriorityBefore" }));
        Assert.That(priorityPostfix.After, Is.Empty);

        var direct = assembly.Patches.Single(p => p.SourceMethod == "ComputePrefix");
        Assert.That(direct.HarmonyOwnerId, Is.EqualTo("FixtureM4.Owner"));

        var staticField = assembly.Patches.Single(p => p.SourceMethod == "FieldPostfix");
        Assert.That(staticField.TargetMethodName, Is.EqualTo("FieldTarget"));
        var helper = assembly.Patches.Single(p => p.SourceMethod == "HelperPostfix");
        Assert.That(helper.TargetMethodName, Is.EqualTo("HelperTarget"));
        var processor = assembly.Patches.Single(p => p.SourceMethod == "ProcessorPrefix");
        Assert.That(processor.TargetMethodName, Is.EqualTo("ProcessorTarget"));

        var plan = HarmonyPlanBuilder.FromScan(scan);
        Assert.That(plan.Entries, Has.Count.EqualTo(10));
        Assert.That(plan.Entries.All(e => e.Discovery == "dynamic"), Is.True);
        Assert.That(plan.Entries.Single(e => e.PatchMethod == "FixtureM4Mod.DynamicPatches:ComputePrefix").Owner, Is.EqualTo("FixtureM4.Owner"));
        Assert.That(plan.Entries.Single(e => e.PatchMethod == "FixtureM4Mod.DynamicPatches:ComputePrefix").ModId, Is.EqualTo("FixtureM4Mod"));
        Assert.That(plan.Entries.Single(e => e.PatchMethod == "FixtureM4Mod.DynamicPatches:MixedTranspiler").Status, Is.EqualTo(HarmonyPlanPatchStatus.Unsupported));
        // Only unresolved dynamic calls stay in the plan's unsupported dynamic call list.
        Assert.That(plan.DynamicCalls, Has.Count.EqualTo(4));
        Assert.That(plan.DynamicCalls.All(c => c.Status == HarmonyPlanPatchStatus.Unsupported), Is.True);
    }

    [Test]
    public void Apply_AppliesDynamicPrefixPostfixAndFinalizerLikeAttributePatches()
    {
        using var fixture = ApplyFixture();
        var report = fixture.Report;

        Assert.That(report.Errors, Is.Empty);
        Assert.That(report.Applied, Has.Count.EqualTo(9));
        Assert.That(report.Skipped, Is.Empty);
        Assert.That(report.Unsupported, Has.Count.EqualTo(1));
        Assert.That(report.Unsupported[0].Patch.SourceMethod, Is.EqualTo("MixedTranspiler"));
        Assert.That(report.Unsupported[0].Reason, Does.Contain("transpiler"));
        Assert.That(report.DynamicCalls, Has.Count.EqualTo(12));

        var plan = HarmonyPlanBuilder.FromReport(report);
        Assert.That(plan.Entries, Has.Count.EqualTo(10));
        Assert.That(plan.Entries.Count(e => e.Status == HarmonyPlanPatchStatus.Applied), Is.EqualTo(9));
        Assert.That(plan.Entries.Count(e => e.Status == HarmonyPlanPatchStatus.Unsupported), Is.EqualTo(1));
        Assert.That(plan.Entries.All(e => e.Discovery == "dynamic"), Is.True);
        Assert.That(plan.DynamicCalls, Has.Count.EqualTo(4));

        var computePrefix = plan.Entries.Single(e => e.PatchMethod == "FixtureM4Mod.DynamicPatches:ComputePrefix");
        Assert.That(computePrefix.Target, Is.EqualTo("FixtureTarget.DynamicTargets::Compute(System.Int32,System.Int32)"));
        Assert.That(computePrefix.Kind, Is.EqualTo(HarmonyPlanPatchKind.Prefix));
        Assert.That(computePrefix.Status, Is.EqualTo(HarmonyPlanPatchStatus.Applied));
        Assert.That(computePrefix.Owner, Is.EqualTo("FixtureM4.Owner"));

        var doublePrefix = plan.Entries.Single(e => e.PatchMethod == "FixtureM4Mod.DynamicPatches:DoublePrefix");
        Assert.That(doublePrefix.Target, Is.EqualTo("FixtureTarget.DynamicTargets::Double(System.Int32)"));
        Assert.That(doublePrefix.Priority, Is.EqualTo(250));
        Assert.That(doublePrefix.Before, Is.EqualTo(new[] { "FixtureM4.Before" }));
        Assert.That(doublePrefix.After, Is.EqualTo(new[] { "FixtureM4.After" }));

        var priorityPostfix = plan.Entries.Single(e => e.PatchMethod == "FixtureM4Mod.DynamicPatches:PriorityPostfix");
        Assert.That(priorityPostfix.Priority, Is.EqualTo(350));
        Assert.That(priorityPostfix.Before, Is.EqualTo(new[] { "FixtureM4.PriorityBefore" }));

        var mixedPrefix = plan.Entries.Single(e => e.PatchMethod == "FixtureM4Mod.DynamicPatches:MixedPrefix");
        Assert.That(mixedPrefix.Status, Is.EqualTo(HarmonyPlanPatchStatus.Applied));
        var mixedTranspiler = plan.Entries.Single(e => e.PatchMethod == "FixtureM4Mod.DynamicPatches:MixedTranspiler");
        Assert.That(mixedTranspiler.Status, Is.EqualTo(HarmonyPlanPatchStatus.Unsupported));
    }

    [Test]
    public void Apply_DynamicPatchedAssembly_ExecutesViaReflection()
    {
        using var fixture = ApplyFixture();
        Assert.That(fixture.Report.Errors, Is.Empty);

        string modCopy = Path.Combine(fixture.OutputDirectory, "FixtureM4Mod.dll");
        File.Copy(ModAssemblyPath, modCopy, overwrite: true);

        var loadContext = new TestLoadContext();
        try
        {
            _ = loadContext.LoadAssembly(modCopy);
            var targetAssembly = loadContext.LoadAssembly(fixture.OutputAssemblyPath);
            var targets = targetAssembly.GetType("FixtureTarget.DynamicTargets", throwOnError: true)!;

            // Inline prefix (bool) + postfix: (2+3)+10 = 15; prefix false skips the original and the postfix still runs: -100+10 = -90.
            var compute = targets.GetMethod("Compute", [typeof(int), typeof(int)])!;
            Assert.That(compute.Invoke(null, [2, 3]), Is.EqualTo(15));
            Assert.That(compute.Invoke(null, [-1, 5]), Is.EqualTo(-90));

            // Local-variable target + HarmonyMethod(MethodInfo, priority, before, after, debug): bool prefix sets the result.
            Assert.That(targets.GetMethod("Double", [typeof(int)])!.Invoke(null, [7]), Is.EqualTo(700));

            // Static readonly MethodInfo fields initialized in the cctor (direct AccessTools and generic helper).
            Assert.That(targets.GetMethod("FieldTarget", [typeof(int)])!.Invoke(null, [1]), Is.EqualTo(1002));
            Assert.That(targets.GetMethod("HelperTarget", [typeof(int)])!.Invoke(null, [1]), Is.EqualTo(8));

            // Harmony.CreateProcessor(target).AddPrefix(...).Patch().
            Assert.That(targets.GetMethod("ProcessorTarget", [typeof(int)])!.Invoke(null, [3]), Is.EqualTo(15));

            // Prefix + transpiler call: prefix applies, transpiler stays unsupported.
            Assert.That(targets.GetMethod("MixedTarget", [typeof(int)])!.Invoke(null, [4]), Is.EqualTo(15));

            // stfld priority/before on a HarmonyMethod cell.
            Assert.That(targets.GetMethod("PriorityTarget", [typeof(int)])!.Invoke(null, [4]), Is.EqualTo(12));

            // Dynamic finalizer replaces the thrown exception.
            var throwMethod = targets.GetMethod("Throw", [typeof(int)])!;
            var thrown = Assert.Throws<TargetInvocationException>(() => throwMethod.Invoke(null, [7]));
            Assert.That(thrown!.InnerException, Is.InstanceOf<InvalidOperationException>());
            Assert.That(thrown.InnerException!.Message, Is.EqualTo("wrapped:boom:7"));
        }
        finally
        {
            loadContext.Unload();
        }
    }

    [Test]
    public void Evaluator_ExposesResolvedAndUnresolvedSites()
    {
        using var assembly = Mono.Cecil.AssemblyDefinition.ReadAssembly(
            ModAssemblyPath,
            new Mono.Cecil.ReaderParameters { ReadSymbols = false, InMemory = true });

        var evaluations = HarmonySiteEvaluator.EvaluateCallSites(assembly);
        Assert.That(evaluations, Has.Count.EqualTo(12));
        Assert.That(evaluations.Count(e => e.Resolved && e.Supported), Is.EqualTo(7));
        Assert.That(evaluations.Count(e => e.Resolved && !e.Supported), Is.EqualTo(1));
        Assert.That(evaluations.Count(e => !e.Resolved), Is.EqualTo(4));
        var mixed = evaluations.Single(e => e.Api == "Patch" && e.Resolved && !e.Supported);
        Assert.That(mixed.Target, Does.Contain("MixedTarget"));
        Assert.That(mixed.PatchCount, Is.EqualTo(2));
        Assert.That(evaluations.Any(e => e.OwnerId == "FixtureM4.Owner" && e.Supported), Is.True);
    }
}
