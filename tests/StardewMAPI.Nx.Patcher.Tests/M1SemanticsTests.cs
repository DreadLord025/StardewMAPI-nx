using System.Reflection;
using System.Runtime.Loader;
using Mono.Cecil;
using Mono.Cecil.Cil;
using NUnit.Framework;

namespace StardewMAPI.Nx.Patcher.Tests;

/// <summary>
/// Tests for the Harmony M1 semantics: conventional patch names, pass-through postfix return, per-class
/// __state, __runOriginal, __args, __originalMethod, ___N, [HarmonyArgument], static/struct __instance,
/// [HarmonyPatch(string)] and [HarmonyBefore]/[HarmonyAfter] ordering.
/// </summary>
[TestFixture]
public sealed class M1SemanticsTests
{
    private static string TargetAssemblyPath => Path.Combine(AppContext.BaseDirectory, "FixtureM1Target.dll");

    private static string ModAssemblyPath => Path.Combine(AppContext.BaseDirectory, "FixtureM1Mod.dll");

    private static string Mod2AssemblyPath => Path.Combine(AppContext.BaseDirectory, "AFixtureM1Mod.dll");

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
        File.Copy(TargetAssemblyPath, Path.Combine(targetDirectory, "FixtureM1Target.dll"));
        string outputDirectory = Path.Combine(workspace, "out");

        var report = new PatchApplier().Apply(new PatchApplyOptions
        {
            ModAssemblyPaths = [ModAssemblyPath, Mod2AssemblyPath],
            TargetDirectories = [targetDirectory],
            OutputDirectory = outputDirectory,
        });

        return new ApplyResult
        {
            Report = report,
            Workspace = workspace,
            OutputDirectory = outputDirectory,
            OutputAssemblyPath = Path.Combine(outputDirectory, "FixtureM1Target.dll"),
        };
    }

    [Test]
    public void ScanAndApply_RecognisesConventionsPassThroughBeforeAfterAndHarmonyArguments()
    {
        var scan = new HarmonyScanner().Scan([ModAssemblyPath, Mod2AssemblyPath]);
        var mod1 = scan.Assemblies.Single(a => a.AssemblyName == "FixtureM1Mod");
        var mod2 = scan.Assemblies.Single(a => a.AssemblyName == "AFixtureM1Mod");

        Assert.That(mod1.Patches, Has.Count.EqualTo(24));
        Assert.That(mod2.Patches, Has.Count.EqualTo(2));

        var conventionPrefix = mod1.Patches.Single(p => p.SourceType == "FixtureM1Mod.ConventionPatch" && p.SourceMethod == "Prefix");
        Assert.That(conventionPrefix.PatchKind, Is.EqualTo(PatchKind.Prefix));
        Assert.That(conventionPrefix.HasRoleAttribute, Is.False);
        Assert.That(conventionPrefix.TargetTypeName, Is.EqualTo("FixtureM1Target.M1Targets"));
        Assert.That(conventionPrefix.TargetMethodName, Is.EqualTo("ConventionTarget"));

        var conventionPostfix = mod1.Patches.Single(p => p.SourceType == "FixtureM1Mod.ConventionPatch" && p.SourceMethod == "Postfix");
        Assert.That(conventionPostfix.PatchKind, Is.EqualTo(PatchKind.Postfix));
        Assert.That(conventionPostfix.HasRoleAttribute, Is.False);

        var conventionFinalizer = mod1.Patches.Single(p => p.SourceType == "FixtureM1Mod.ConventionFinalizerPatch");
        Assert.That(conventionFinalizer.PatchKind, Is.EqualTo(PatchKind.Finalizer));
        Assert.That(conventionFinalizer.HasRoleAttribute, Is.False);

        var conventionTranspiler = mod1.Patches.Single(p => p.SourceType == "FixtureM1Mod.ConventionTranspilerPatch");
        Assert.That(conventionTranspiler.PatchKind, Is.EqualTo(PatchKind.Transpiler));
        Assert.That(conventionTranspiler.HasRoleAttribute, Is.False);

        Assert.That(mod1.Patches.Any(p => p.SourceMethod == "Helper"), Is.False);

        var stringMethod = mod1.Patches.Single(p => p.SourceType == "FixtureM1Mod.StringMethodNamePostfixPatch");
        Assert.That(stringMethod.TargetTypeName, Is.EqualTo("FixtureM1Target.M1Targets"));
        Assert.That(stringMethod.TargetMethodName, Is.EqualTo("StringMethodTarget"));

        var before = mod1.Patches.Single(p => p.SourceType == "FixtureM1Mod.OrderBeforeMod2Postfix");
        Assert.That(before.Priority, Is.EqualTo(400));
        Assert.That(before.Before, Is.EqualTo(new[] { "AFixtureM1Mod" }));
        Assert.That(before.After, Is.Empty);

        var after = mod2.Patches.Single(p => p.SourceType == "FixtureM1Mod2.OrderAfterMod1Postfix");
        Assert.That(after.Priority, Is.EqualTo(900));
        Assert.That(after.After, Is.EqualTo(new[] { "FixtureM1Mod" }));
        Assert.That(after.Before, Is.Empty);

        using var fixture = ApplyFixture();
        var report = fixture.Report;
        Assert.That(report.Errors, Is.Empty);
        Assert.That(report.Skipped, Is.Empty);
        Assert.That(report.Unsupported, Has.Count.EqualTo(1));
        Assert.That(report.Unsupported[0].Patch.SourceType, Is.EqualTo("FixtureM1Mod.ConventionTranspilerPatch"));
        Assert.That(report.Applied, Has.Count.EqualTo(25));
        Assert.That(report.DynamicCalls, Is.Empty);

        var plan = HarmonyPlanBuilder.FromReport(report);
        Assert.That(plan.Entries, Has.Count.EqualTo(26));
        var conventionEntry = plan.Entries.Single(e => e.PatchMethod == "FixtureM1Mod.ConventionPatch:Prefix");
        Assert.That(conventionEntry.Discovery, Is.EqualTo("convention"));
        Assert.That(conventionEntry.Status, Is.EqualTo(HarmonyPlanPatchStatus.Applied));
        var attributeEntry = plan.Entries.Single(e => e.PatchMethod == "FixtureM1Mod.PassThroughPostfixPatch:Postfix");
        Assert.That(attributeEntry.Discovery, Is.EqualTo("attribute"));
        Assert.That(attributeEntry.Status, Is.EqualTo(HarmonyPlanPatchStatus.Applied));
        Assert.That(attributeEntry.Kind, Is.EqualTo(HarmonyPlanPatchKind.Postfix));

        var planBefore = plan.Entries.Single(e => e.PatchMethod == "FixtureM1Mod.OrderBeforeMod2Postfix:Postfix");
        Assert.That(planBefore.Before, Is.EqualTo(new[] { "AFixtureM1Mod" }));
        var planAfter = plan.Entries.Single(e => e.PatchMethod == "FixtureM1Mod2.OrderAfterMod1Postfix:Postfix");
        Assert.That(planAfter.After, Is.EqualTo(new[] { "FixtureM1Mod" }));
        Assert.That(planAfter.Owner, Is.EqualTo("AFixtureM1Mod"));

        // Scan-only plans classify a pass-through postfix as supported (skipped, not unsupported).
        var scanPlan = HarmonyPlanBuilder.FromScan(scan);
        var scanPassThrough = scanPlan.Entries.Single(e => e.PatchMethod == "FixtureM1Mod.PassThroughPostfixPatch:Postfix");
        Assert.That(scanPassThrough.Status, Is.EqualTo(HarmonyPlanPatchStatus.Skipped));
        Assert.That(scanPassThrough.Reason, Does.Not.Contain("not supported"));
    }

    [Test]
    public void Apply_M1PatchedAssembly_ExecutesViaReflection()
    {
        using var fixture = ApplyFixture();
        Assert.That(fixture.Report.Errors, Is.Empty);

        string mod1Copy = Path.Combine(fixture.OutputDirectory, "FixtureM1Mod.dll");
        string mod2Copy = Path.Combine(fixture.OutputDirectory, "AFixtureM1Mod.dll");
        File.Copy(ModAssemblyPath, mod1Copy, overwrite: true);
        File.Copy(Mod2AssemblyPath, mod2Copy, overwrite: true);

        var loadContext = new PatchedAssemblyLoadContext();
        try
        {
            var targetAssembly = loadContext.LoadAssembly(fixture.OutputAssemblyPath);
            var mod1Assembly = loadContext.LoadAssembly(mod1Copy);
            _ = loadContext.LoadAssembly(mod2Copy);

            var targetsType = targetAssembly.GetType("FixtureM1Target.M1Targets", throwOnError: true)!;
            var targets = Activator.CreateInstance(targetsType)!;

            // Convention names.
            var convention = targetsType.GetMethod("ConventionTarget", [typeof(int)])!;
            Assert.That(convention.Invoke(targets, [3]), Is.EqualTo(11));
            Assert.That(convention.Invoke(targets, [-1]), Is.EqualTo(5));

            // Convention finalizer replaces the thrown exception.
            var conventionFinalizer = targetsType.GetMethod("ConventionFinalizerTarget", [typeof(int)])!;
            var wrapped = Assert.Throws<TargetInvocationException>(() => conventionFinalizer.Invoke(targets, [7]));
            Assert.That(wrapped!.InnerException, Is.InstanceOf<InvalidOperationException>());
            Assert.That(wrapped.InnerException!.Message, Is.EqualTo("wrapped:conv:7"));

            // Pass-through postfix return.
            Assert.That(targetsType.GetMethod("PassThroughTarget", [typeof(int)])!.Invoke(targets, [4]), Is.EqualTo(50));

            // Void postfixes run before pass-through postfixes regardless of priority: (4+1)+1=6, *10=60.
            Assert.That(targetsType.GetMethod("PassThroughAndVoidTarget", [typeof(int)])!.Invoke(targets, [4]), Is.EqualTo(60));

            // __runOriginal.
            var runOriginalPatchType = mod1Assembly.GetType("FixtureM1Mod.RunOriginalPatch", throwOnError: true)!;
            var observed = runOriginalPatchType.GetProperty("Observed")!;
            var runOriginal = targetsType.GetMethod("RunOriginalTarget", [typeof(int)])!;
            Assert.That(runOriginal.Invoke(targets, [5]), Is.EqualTo(106));
            Assert.That(observed.GetValue(null), Is.EqualTo(true));
            Assert.That(runOriginal.Invoke(targets, [-1]), Is.EqualTo(207));
            Assert.That(observed.GetValue(null), Is.EqualTo(false));

            // __args (by-value and ref args written back).
            Assert.That(targetsType.GetMethod("ArgsTarget", [typeof(int), typeof(int), typeof(string)])!.Invoke(targets, [1, 2, "xyz"]), Is.EqualTo(207));
            var refArgs = targetsType.GetMethod("RefArgsTarget", [typeof(int).MakeByRefType()])!;
            object?[] refArgsValues = [10];
            Assert.That(refArgs.Invoke(targets, refArgsValues), Is.EqualTo(25));
            Assert.That(refArgsValues[0], Is.EqualTo(25));

            // __originalMethod.
            Assert.That(targetsType.GetMethod("OriginalMethodTarget", [typeof(int)])!.Invoke(targets, [5]), Is.EqualTo(16));

            // [HarmonyArgument] by name/index on parameter and (index, newName) on class.
            Assert.That(targetsType.GetMethod("ArgumentTarget", [typeof(int), typeof(string)])!.Invoke(targets, [2, "abc"]), Is.EqualTo(10));
            Assert.That(targetsType.GetMethod("ArgumentNamedTarget", [typeof(int), typeof(string)])!.Invoke(targets, [2, "abc"]), Is.EqualTo(325));

            // [HarmonyBefore]/[HarmonyAfter] ordering: digits 1,2,3,4,5.
            Assert.That(targetsType.GetMethod("OrderTarget", [typeof(int)])!.Invoke(targets, [0]), Is.EqualTo(12345));

            // __instance on static target is null; by-value and ref struct __instance.
            Assert.That(targetsType.GetMethod("StaticTarget", BindingFlags.Public | BindingFlags.Static)!.Invoke(null, [5]), Is.EqualTo(17));
            var structType = targetAssembly.GetType("FixtureM1Target.StructTarget", throwOnError: true)!;
            object boxedStruct = Activator.CreateInstance(structType)!;
            structType.GetField("Value")!.SetValue(boxedStruct, 3);
            Assert.That(structType.GetMethod("Compute")!.Invoke(boxedStruct, [2]), Is.EqualTo(305));
            Assert.That(structType.GetMethod("Mutate")!.Invoke(boxedStruct, [2]), Is.EqualTo(15));

            // ___N numeric field index (field 0 = alpha = 3).
            var fieldIndexType = targetAssembly.GetType("FixtureM1Target.FieldIndexTarget", throwOnError: true)!;
            Assert.That(fieldIndexType.GetMethod("Read")!.Invoke(Activator.CreateInstance(fieldIndexType)!, null), Is.EqualTo(33));

            // [HarmonyPatch(string)] method name + untouched transpiler target.
            Assert.That(targetsType.GetMethod("StringMethodTarget", [typeof(int)])!.Invoke(targets, [5]), Is.EqualTo(17));
            Assert.That(targetsType.GetMethod("MemberTarget", [typeof(int)])!.Invoke(targets, [4]), Is.EqualTo(4));
        }
        finally
        {
            loadContext.Unload();
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }
    }

    [Test]
    public void Apply_M1PatchedIl_HasExpectedShape()
    {
        using var fixture = ApplyFixture();
        Assert.That(fixture.Report.Errors, Is.Empty);

        using var assembly = AssemblyDefinition.ReadAssembly(fixture.OutputAssemblyPath);
        var module = assembly.MainModule;
        var m1 = module.GetType("FixtureM1Target.M1Targets")!;

        // Pass-through postfix: the returned value is stored back into the result local after the call.
        var passThrough = GetMethod(m1, "PassThroughTarget");
        int passCall = CallIndex(passThrough, "FixtureM1Mod.PassThroughPostfixPatch", "Postfix");
        Assert.That(passThrough.Body.Instructions[passCall + 1].OpCode, Is.EqualTo(OpCodes.Stloc));

        // Ordering by priority + before/after dependency graph.
        var order = GetMethod(m1, "OrderTarget");
        var orderCalls = new[]
        {
            CallIndex(order, "FixtureM1Mod.OrderHighPostfix", "Postfix"),
            CallIndex(order, "FixtureM1Mod.OrderBeforeMod2Postfix", "Postfix"),
            CallIndex(order, "FixtureM1Mod2.OrderTieOtherPostfix", "Postfix"),
            CallIndex(order, "FixtureM1Mod.OrderLowPostfix", "Postfix"),
            CallIndex(order, "FixtureM1Mod2.OrderAfterMod1Postfix", "Postfix"),
        };
        Assert.That(orderCalls, Is.Ordered);

        // __args: object[] local, boxing and stelem/ldelem.
        var args = GetMethod(m1, "ArgsTarget");
        Assert.That(args.Body.Instructions.Any(i => i.OpCode.Code == Code.Newarr && i.Operand is TypeReference t && t.FullName == "System.Object"), Is.True);
        Assert.That(args.Body.Instructions.Any(i => i.OpCode.Code == Code.Stelem_Ref), Is.True);
        Assert.That(args.Body.Instructions.Count(i => i.OpCode.Code == Code.Ldelem_Ref), Is.GreaterThanOrEqualTo(4));

        // Static target __instance -> ldnull before the postfix call.
        var staticTarget = GetMethod(m1, "StaticTarget");
        int staticCall = CallIndex(staticTarget, "FixtureM1Mod.StaticInstancePostfixPatch", "Postfix");
        Assert.That(staticTarget.Body.Instructions.Take(staticCall).Any(i => i.OpCode.Code == Code.Ldnull), Is.True);

        // __originalMethod: ldtoken + MethodBase.GetMethodFromHandle.
        var originalMethod = GetMethod(m1, "OriginalMethodTarget");
        Assert.That(originalMethod.Body.Instructions.Any(i => i.OpCode.Code == Code.Ldtoken), Is.True);
        Assert.That(originalMethod.Body.Instructions.Any(i => i.OpCode.Code == Code.Call && i.Operand is MethodReference mr && mr.Name == "GetMethodFromHandle"), Is.True);

        // Struct __instance by value: ldobj on the target struct.
        var structType = module.GetType("FixtureM1Target.StructTarget")!;
        var compute = structType.Methods.Single(m => m.Name == "Compute");
        Assert.That(compute.Body.Instructions.Any(i => i.OpCode.Code == Code.Ldobj && i.Operand is TypeReference t && t.FullName == "FixtureM1Target.StructTarget"), Is.True);

        // ___N numeric field index -> field 0 (alpha).
        var fieldIndex = module.GetType("FixtureM1Target.FieldIndexTarget")!;
        var read = fieldIndex.Methods.Single(m => m.Name == "Read");
        Assert.That(read.Body.Instructions.Any(i => i.OpCode.Code == Code.Ldfld && i.Operand is FieldReference f && f.Name == "alpha"), Is.True);

        // __runOriginal local and guard branch.
        var runOriginal = GetMethod(m1, "RunOriginalTarget");
        Assert.That(runOriginal.Body.Instructions.Any(i => i.OpCode.Code == Code.Ldc_I4_1), Is.True);
        Assert.That(runOriginal.Body.Instructions.Any(i => i.OpCode.Code == Code.Brfalse), Is.True);
    }

    private sealed class PatchedAssemblyLoadContext : AssemblyLoadContext
    {
        private readonly Dictionary<string, Assembly> _assemblies = new(StringComparer.OrdinalIgnoreCase);

        public PatchedAssemblyLoadContext()
            : base(isCollectible: true)
        {
        }

        public Assembly LoadAssembly(string path)
        {
            var name = AssemblyName.GetAssemblyName(path).Name ?? throw new InvalidOperationException($"Assembly has no name: {path}");
            var bytes = File.ReadAllBytes(path);
            var assembly = LoadFromStream(new MemoryStream(bytes));
            _assemblies[name] = assembly;
            return assembly;
        }

        protected override Assembly? Load(AssemblyName assemblyName) =>
            assemblyName.Name is not null && _assemblies.TryGetValue(assemblyName.Name, out var assembly)
                ? assembly
                : null;
    }

    private static MethodDefinition GetMethod(TypeDefinition type, string methodName) =>
        type.Methods.Single(m => m.Name == methodName && m.HasBody);

    private static int CallIndex(MethodDefinition method, string declaringTypeName, string methodName)
    {
        var indices = new List<int>();
        for (int i = 0; i < method.Body.Instructions.Count; i++)
        {
            if (method.Body.Instructions[i].Operand is MethodReference reference &&
                reference.DeclaringType.FullName == declaringTypeName &&
                reference.Name == methodName)
            {
                indices.Add(i);
            }
        }

        Assert.That(indices, Has.Count.EqualTo(1), $"Expected one call to {declaringTypeName}::{methodName}");
        return indices[0];
    }
}
