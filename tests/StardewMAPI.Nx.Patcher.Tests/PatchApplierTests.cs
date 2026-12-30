using System.Reflection;
using System.Runtime.Loader;
using Mono.Cecil;
using Mono.Cecil.Cil;
using NUnit.Framework;

namespace StardewMAPI.Nx.Patcher.Tests;

[TestFixture]
public sealed class PatchApplierTests
{
    private sealed class ApplyFixtureResult : IDisposable
    {
        public required PatchApplicationReport Report { get; init; }

        public required string Workspace { get; init; }

        public required string TargetDirectory { get; init; }

        public required string OutputDirectory { get; init; }

        public required string OutputAssemblyPath { get; init; }

        public void Dispose() => TestPaths.TryDeleteDirectory(Workspace);
    }

    private static string? _patchedFixtureModPath;

    private static ApplyFixtureResult ApplyFixture()
    {
        string workspace = TestPaths.CreateTempWorkspace();
        string targetDirectory = Path.Combine(workspace, "target");
        Directory.CreateDirectory(targetDirectory);
        File.Copy(TestPaths.FixtureTargetAssembly, Path.Combine(targetDirectory, "FixtureTarget.dll"));
        string outputDirectory = Path.Combine(workspace, "out");

        var report = new PatchApplier().Apply(new PatchApplyOptions
        {
            ModAssemblyPaths = [TestPaths.FixtureModAssembly],
            TargetDirectories = [targetDirectory],
            OutputDirectory = outputDirectory,
        });
        _patchedFixtureModPath = Path.Combine(outputDirectory, "mods", "FixtureMod.dll");

        return new ApplyFixtureResult
        {
            Report = report,
            Workspace = workspace,
            TargetDirectory = targetDirectory,
            OutputDirectory = outputDirectory,
            OutputAssemblyPath = Path.Combine(outputDirectory, "FixtureTarget.dll"),
        };
    }

    [Test]
    public void Apply_ClassifiesAllScannedPatchesAndWritesTargetAssembly()
    {
        using var fixture = ApplyFixture();
        var report = fixture.Report;

        Assert.That(report.Errors, Is.Empty);
        Assert.That(report.AppliedCount, Is.EqualTo(37));
        Assert.That(report.SkippedCount, Is.EqualTo(3));
        Assert.That(report.UnsupportedCount, Is.EqualTo(6));
        Assert.That(report.DynamicCalls, Has.Count.EqualTo(3));
        Assert.That(report.TargetAssembliesWritten, Is.EqualTo(new[] { Path.GetFullPath(fixture.OutputAssemblyPath) }));
        Assert.That(File.Exists(fixture.OutputAssemblyPath), Is.True);

        var appliedTypes = report.Applied.Select(e => e.Patch.SourceType).ToHashSet(StringComparer.Ordinal);
        Assert.That(appliedTypes, Is.EquivalentTo(new[]
        {
            "FixtureMod.AddPrefixPatch",
            "FixtureMod.AddPostfixPatch",
            "FixtureMod.MultiplyPostfixPatch",
            "FixtureMod.ComputeThreePostfixPatch",
            "FixtureMod.BranchPostfixPatch",
            "FixtureMod.ResetPrefixPatch",
            "FixtureMod.TypeNameOnlyPrefixPatch",
            "FixtureMod.OrderedHighPriorityPostfix",
            "FixtureMod.OrderedLowPriorityPostfix",
            "FixtureMod.MethodLevelPatch",
            "FixtureMod.NotifyPostfixPatch",
            "FixtureMod.TotalGetterPostfixPatch",
            "FixtureMod.NegateFinalizerPatch",
            "FixtureMod.NegateStatePrefixPatch",
            "FixtureMod.StateSharedPatch",
            "FixtureMod.StateSkipPatch",
            "FixtureMod.StateConflictingPatch",
            "FixtureMod.RefArgPrefix",
            "FixtureMod.RefParamPrefix",
            "FixtureMod.MultipleAttributePostfix",
            "FixtureMod.FinalizerSwallowPatch",
            "FixtureMod.FinalizerReplacePatch",
            "FixtureMod.FinalizerVoidPatch",
            "FixtureMod.FinalizerStatePatch",
            "FixtureMod.FinalizerSuccessPostfix",
            "FixtureMod.FinalizerSuccessPatch",
            "FixtureMod.FinalizerPassthroughPatch",
            "FixtureMod.FinalizerRefExceptionPatch",
            "FixtureMod.FinalizerChainHighPriority",
            "FixtureMod.FinalizerChainLowPriority",
            "FixtureMod.FinalizerOnBranchPatch",
            "FixtureMod.EhTargetFinalizer",
        }));

        var addPrefix = report.Applied.Single(e => e.Patch.SourceType == "FixtureMod.AddPrefixPatch");
        Assert.That(addPrefix.ResolvedTargetType, Is.EqualTo("FixtureTarget.Calculator"));
        Assert.That(addPrefix.ResolvedTargetMethod, Is.EqualTo("FixtureTarget.Calculator::Add(System.Int32,System.Int32)"));
        Assert.That(addPrefix.OutputAssemblyPath, Is.EqualTo(Path.GetFullPath(fixture.OutputAssemblyPath)));
        Assert.That(addPrefix.Reason, Does.Contain("bool guard"));
        Assert.That(addPrefix.Warnings, Is.Empty);

        // Non-public patch methods are still applied, with an accessibility warning.
        var resetPrefix = report.Applied.Single(e => e.Patch.SourceType == "FixtureMod.ResetPrefixPatch");
        Assert.That(resetPrefix.Warnings, Has.Some.Contains("not public"));

        var branchPostfix = report.Applied.Single(e => e.Patch.SourceType == "FixtureMod.BranchPostfixPatch");
        Assert.That(branchPostfix.Reason, Does.Contain("2 return point"));

        var skipped = report.Skipped.ToDictionary(e => e.Patch.SourceType, e => e.Reason, StringComparer.Ordinal);
        Assert.That(skipped["FixtureMod.MissingMethodPrefixPatch"], Does.Contain("NoSuchMethod"));
        Assert.That(skipped["FixtureMod.MissingTypePrefixPatch"], Does.Contain("NoSuchType"));
        Assert.That(skipped["FixtureMod.MissingAssemblyPrefixPatch"], Does.Contain("GhostAssembly"));

        var unsupported = report.Unsupported.ToDictionary(e => e.Patch.SourceType, e => e.Reason, StringComparer.Ordinal);
        Assert.That(unsupported["FixtureMod.SubtractTranspilerPatch"], Does.Contain("transpiler").IgnoreCase);
        Assert.That(unsupported["FixtureMod.NegateInstancePrefixPatch"], Does.Contain("instance").IgnoreCase);
        Assert.That(unsupported["FixtureMod.NegateMissingFieldPrefixPatch"], Does.Contain("doesNotExist"));
        Assert.That(unsupported["FixtureMod.StateConflictingPatch"], Does.Contain("__state"));
        Assert.That(unsupported["FixtureMod.StateConflictingPatch"], Does.Contain("System.String"));
        Assert.That(unsupported["FixtureMod.ExceptionInPrefix"], Does.Contain("__exception"));
        Assert.That(unsupported["FixtureMod.ExceptionInPrefix"], Does.Contain("finalizer").IgnoreCase);
        Assert.That(unsupported["FixtureMod.InvalidFinalizerReturn"], Does.Contain("finalizer return type"));
        // EH targets are applied by the EH-aware injector (no longer reported unsupported).
        Assert.That(report.Applied.Any(e => e.Patch.SourceType == "FixtureMod.EhTargetFinalizer"), Is.True);

        // Finalizers and __state patches are now applied; the incompatible postfix does not block its prefix.
        var finalizerEntry = report.Applied.Single(e => e.Patch.SourceType == "FixtureMod.FinalizerReplacePatch");
        Assert.That(finalizerEntry.Patch.PatchKind, Is.EqualTo(PatchKind.Finalizer));
        Assert.That(finalizerEntry.Reason, Does.Contain("finalizer").IgnoreCase);
        Assert.That(report.Applied.Any(e => e.Patch.SourceType == "FixtureMod.StateConflictingPatch" && e.Patch.PatchKind == PatchKind.Prefix), Is.True);
    }

    [Test]
    public void Apply_InjectsPrefixAndPostfixCallsIntoIl()
    {
        using var fixture = ApplyFixture();
        Assert.That(fixture.Report.Errors, Is.Empty);

        using var assembly = AssemblyDefinition.ReadAssembly(fixture.OutputAssemblyPath);
        var module = assembly.MainModule;

        Assert.That(module.AssemblyReferences.Any(r => r.Name == "FixtureMod"), Is.True, "patched target must reference the mod assembly");

        // Add: bool prefix at entry, postfix before the original ret and the prefix's skip ret.
        var add = GetMethod(module, "FixtureTarget.Calculator", "Add", 2);
        var addPrefixCalls = CallIndices(add, "FixtureMod.AddPrefixPatch", "Prefix");
        var addPostfixCalls = CallIndices(add, "FixtureMod.AddPostfixPatch", "Postfix");
        Assert.That(addPrefixCalls, Has.Count.EqualTo(1));
        Assert.That(addPostfixCalls, Has.Count.EqualTo(2));
        Assert.That(addPrefixCalls[0], Is.LessThan(addPostfixCalls.Min()));
        Assert.That(add.Body.Instructions[addPrefixCalls[0]].OpCode, Is.EqualTo(OpCodes.Call));
        // Harmony __runOriginal model: the bool prefix result is stored in the run-original local, a
        // guarded Brfalse skips the original body, and the prefix skip path runs postfixes at the end.
        Assert.That(add.Body.Instructions.Any(i => i.OpCode.Code == Code.Brfalse), Is.True);
        Assert.That(add.Body.Instructions.Any(i => i.OpCode.Code == Code.Stloc && i.Operand is VariableDefinition), Is.True);
        Assert.That(add.Body.Variables, Has.Count.EqualTo(2)); // result + __runOriginal
        int skipPostfixCall = addPostfixCalls.Max();
        Assert.That(skipPostfixCall, Is.GreaterThan(addPrefixCalls[0]));
        Assert.That(addPostfixCalls.Count, Is.EqualTo(2)); // original ret block + skip block
        Assert.That(add.Body.Instructions[^1].OpCode.Code, Is.EqualTo(Code.Ret));

        // Multiply: static target, postfix with ref __result and positional args __0/__1.
        var multiply = GetMethod(module, "FixtureTarget.Calculator", "Multiply", 2);
        var multiplyCalls = CallIndices(multiply, "FixtureMod.MultiplyPostfixPatch", "Postfix");
        Assert.That(multiplyCalls, Has.Count.EqualTo(1));
        Assert.That(multiply.Body.Instructions[^1].OpCode.Code, Is.EqualTo(Code.Ret));
        Assert.That(multiplyCalls[0], Is.LessThan(multiply.Body.Instructions.Count - 1));
        Assert.That(multiply.Body.Variables, Has.Count.EqualTo(1));
        Assert.That(multiply.Body.Instructions.Any(i => i.OpCode.Code == Code.Ldloca), Is.True);

        // Compute: parameter-type metadata selects the 3-argument overload only.
        var computeThree = GetMethod(module, "FixtureTarget.Calculator", "Compute", 3);
        Assert.That(CallIndices(computeThree, "FixtureMod.ComputeThreePostfixPatch", "Postfix"), Has.Count.EqualTo(1));
        var computeOne = GetMethod(module, "FixtureTarget.Calculator", "Compute", 1);
        Assert.That(FixtureModCalls(computeOne), Is.Empty);

        // AddWithBranch: a postfix call is injected before every ret instruction.
        var branch = GetMethod(module, "FixtureTarget.Calculator", "AddWithBranch", 2);
        var branchCalls = CallIndices(branch, "FixtureMod.BranchPostfixPatch", "Postfix");
        var branchRets = RetIndices(branch);
        Assert.That(branchCalls, Has.Count.EqualTo(2));
        Assert.That(branchRets, Has.Count.EqualTo(2));
        foreach (int ret in branchRets)
        {
            Assert.That(ret, Is.GreaterThan(1));
            Assert.That(branch.Body.Instructions[ret - 1].OpCode, Is.EqualTo(OpCodes.Ldloc));
            var callInstruction = branch.Body.Instructions[ret - 2];
            Assert.That(callInstruction.OpCode, Is.EqualTo(OpCodes.Call));
            var reference = (MethodReference)callInstruction.Operand;
            Assert.That(reference.DeclaringType.FullName, Is.EqualTo("FixtureMod.BranchPostfixPatch"));
            Assert.That(reference.Name, Is.EqualTo("Postfix"));
        }

        // Reset: void prefix injected at method entry. The patch class is non-public, so the
        // injected call targets a generated public forwarder in the mod assembly and the
        // original patch method keeps its visibility (mods reflect on it with BindingFlags.NonPublic).
        var reset = GetMethod(module, "FixtureTarget.Calculator", "Reset", 0);
        var resetCalls = CallIndices(reset, "FixtureMod.ResetPrefixPatch", "Prefix");
        Assert.That(resetCalls, Is.EqualTo(new[] { 0 }));
        var resetInstruction = reset.Body.Instructions[0];
        Assert.That(resetInstruction.OpCode, Is.EqualTo(OpCodes.Call));
        var forwarderRef = (MethodReference)resetInstruction.Operand;
        Assert.That(forwarderRef.DeclaringType.FullName, Is.EqualTo("StardewMAPI.Nx.PatchForwarders"));
        Assert.That(forwarderRef.Name, Does.StartWith("F_"));
        using (var modAssembly = AssemblyDefinition.ReadAssembly(_patchedFixtureModPath ?? TestPaths.FixtureModAssembly))
        {
            var forwarder = modAssembly.MainModule.Types
                .Single(t => t.FullName == "StardewMAPI.Nx.PatchForwarders").Methods
                .Single(m => m.Name == forwarderRef.Name);
            Assert.That(forwarder.IsPublic && forwarder.IsStatic, Is.True);
            var forwardCall = forwarder.Body.Instructions.Single(i => i.OpCode.Code == Code.Call);
            Assert.That(((MethodReference)forwardCall.Operand).FullName, Is.EqualTo("System.Void FixtureMod.ResetPrefixPatch::Prefix()"));
            var originalType = modAssembly.MainModule.Types.Single(t => t.FullName == "FixtureMod.ResetPrefixPatch");
            Assert.That(originalType.IsPublic, Is.False, "original patch type visibility must stay untouched");
        }

        // Subtract: TypeName target + transpiler is reported unsupported and not injected.
        var subtract = GetMethod(module, "FixtureTarget.Calculator", "Subtract", 2);
        var subtractCalls = CallIndices(subtract, "FixtureMod.TypeNameOnlyPrefixPatch", "Subtract");
        Assert.That(subtractCalls, Has.Count.EqualTo(1));
        Assert.That(subtractCalls[0], Is.LessThan(RetIndices(subtract).Min()));
        Assert.That(FixtureModCalls(subtract).Any(c => c.DeclaringType.Name == "SubtractTranspilerPatch"), Is.False);

        // Ordered: two postfixes run in descending priority (600 before 100).
        var ordered = GetMethod(module, "FixtureTarget.Calculator", "Ordered", 1);
        var high = CallIndices(ordered, "FixtureMod.OrderedHighPriorityPostfix", "Postfix");
        var low = CallIndices(ordered, "FixtureMod.OrderedLowPriorityPostfix", "Postfix");
        Assert.That(high, Has.Count.EqualTo(1));
        Assert.That(low, Has.Count.EqualTo(1));
        Assert.That(high[0], Is.LessThan(low[0]));
        Assert.That(RetIndices(ordered), Has.Count.EqualTo(1));
        Assert.That(high[0], Is.LessThan(RetIndices(ordered)[0]));
        Assert.That(low[0], Is.LessThan(RetIndices(ordered)[0]));

        // Property getter target: MethodType.Getter resolves get_Total.
        var getter = GetMethod(module, "FixtureTarget.Calculator", "get_Total", 0);
        Assert.That(CallIndices(getter, "FixtureMod.TotalGetterPostfixPatch", "Postfix"), Has.Count.EqualTo(1));

        // Method-level [HarmonyPatch]: prefix injected into MethodLevelTarget.
        var methodLevel = GetMethod(module, "FixtureTarget.Calculator", "MethodLevelTarget", 1);
        var methodLevelCalls = CallIndices(methodLevel, "FixtureMod.MethodLevelPatch", "Prefix");
        Assert.That(methodLevelCalls, Has.Count.EqualTo(1));
        Assert.That(methodLevelCalls[0], Is.LessThan(RetIndices(methodLevel).Min()));

        // Void target: postfix is injected without allocating a result local.
        var notify = GetMethod(module, "FixtureTarget.Calculator", "Notify", 1);
        var notifyCalls = CallIndices(notify, "FixtureMod.NotifyPostfixPatch", "Postfix");
        var notifyRets = RetIndices(notify);
        Assert.That(notifyCalls, Has.Count.EqualTo(1));
        Assert.That(notifyRets, Has.Count.EqualTo(1));
        Assert.That(notifyCalls[0], Is.LessThan(notifyRets[0]));
        Assert.That(notify.Body.Variables, Is.Empty);

        // Negate: previously unsupported finalizer + __state prefix are now injected.
        var negate = GetMethod(module, "FixtureTarget.Calculator", "Negate", 1);
        Assert.That(CallIndices(negate, "FixtureMod.NegateStatePrefixPatch", "Prefix"), Has.Count.EqualTo(1));
        Assert.That(CallIndices(negate, "FixtureMod.NegateFinalizerPatch", "Finalizer"), Has.Count.EqualTo(1));
        Assert.That(negate.Body.HasExceptionHandlers, Is.True);

        // Probe.StateTarget: __state prefixes run in priority order before the state-consuming postfix.
        var stateTarget = GetMethod(module, "FixtureTarget.Probe", "StateTarget", 1);
        var stateHigh = CallIndices(stateTarget, "FixtureMod.StateSharedPatch", "Prefix");
        var stateLow = CallIndices(stateTarget, "FixtureMod.StateSharedPatch", "Prefix2");
        var stateRead = CallIndices(stateTarget, "FixtureMod.StateSharedPatch", "ReadPrefix");
        var statePostfix = CallIndices(stateTarget, "FixtureMod.StateSharedPatch", "Postfix");
        Assert.That(stateHigh, Has.Count.EqualTo(1));
        Assert.That(stateLow, Has.Count.EqualTo(1));
        Assert.That(stateRead, Has.Count.EqualTo(1));
        Assert.That(statePostfix, Has.Count.EqualTo(1));
        Assert.That(stateHigh[0], Is.LessThan(stateLow[0]));
        Assert.That(stateLow[0], Is.LessThan(stateRead[0]));
        Assert.That(stateRead[0], Is.LessThan(statePostfix[0]));
        Assert.That(stateTarget.Body.Variables, Has.Count.EqualTo(2)); // result + __state
        Assert.That(stateTarget.Body.Instructions.Any(i => i.OpCode.Code == Code.Ldloca), Is.True);

        // Probe.StateSkipTarget: bool prefix skip path still runs the postfix with __state.
        var stateSkip = GetMethod(module, "FixtureTarget.Probe", "StateSkipTarget", 1);
        Assert.That(CallIndices(stateSkip, "FixtureMod.StateSkipPatch", "Prefix"), Has.Count.EqualTo(1));
        Assert.That(CallIndices(stateSkip, "FixtureMod.StateSkipPatch", "Postfix"), Has.Count.EqualTo(2));

        // Probe.RefArgTarget: ref patch parameter bound to a by-value target argument uses ldarga.
        var refArg = GetMethod(module, "FixtureTarget.Probe", "RefArgTarget", 1);
        Assert.That(CallIndices(refArg, "FixtureMod.RefArgPrefix", "Prefix"), Has.Count.EqualTo(1));
        Assert.That(refArg.Body.Instructions.Any(i => i.OpCode.Code == Code.Ldarga), Is.True);

        // Probe.MultipleAttributeTarget: merged [HarmonyPatch] attributes resolve and apply.
        var multipleAttribute = GetMethod(module, "FixtureTarget.Probe", "MultipleAttributeTarget", 1);
        Assert.That(CallIndices(multipleAttribute, "FixtureMod.MultipleAttributePostfix", "Postfix"), Has.Count.EqualTo(1));

        // Probe.FinalizerThrow: finalizer wraps the body in a try/catch for System.Exception.
        var finalizerThrow = GetMethod(module, "FixtureTarget.Probe", "FinalizerThrow", 1);
        Assert.That(finalizerThrow.Body.HasExceptionHandlers, Is.True);
        var catchHandler = finalizerThrow.Body.ExceptionHandlers.Single();
        Assert.That(catchHandler.HandlerType, Is.EqualTo(ExceptionHandlerType.Catch));
        Assert.That(catchHandler.CatchType?.FullName, Is.EqualTo("System.Exception"));
        Assert.That(CallIndices(finalizerThrow, "FixtureMod.FinalizerSwallowPatch", "Finalizer"), Has.Count.EqualTo(1));
        Assert.That(finalizerThrow.Body.Instructions.Any(i => i.OpCode.Code == Code.Throw), Is.True);
        Assert.That(finalizerThrow.Body.Instructions.Any(i => i.OpCode.Code is Code.Leave or Code.Leave_S), Is.True);

        // Untouched target keeps its original IL.
        using var original = AssemblyDefinition.ReadAssembly(TestPaths.FixtureTargetAssembly);
        Assert.That(DescribeInstructions(GetMethod(module, "FixtureTarget.Calculator", "Untouched", 2)),
            Is.EqualTo(DescribeInstructions(GetMethod(original.MainModule, "FixtureTarget.Calculator", "Untouched", 2))));

        // Probe.EhTarget (existing try/catch): applied by the EH-aware injector. The original
        // InvalidOperationException catch stays, the body is nested in the outer finalizer try/catch, and
        // the original ret is rewritten in place to capture the result and leave the outer try.
        var ehTarget = GetMethod(module, "FixtureTarget.Probe", "EhTarget", 1);
        Assert.That(CallIndices(ehTarget, "FixtureMod.EhTargetFinalizer", "Finalizer"), Has.Count.EqualTo(1));
        Assert.That(ehTarget.Body.HasExceptionHandlers, Is.True);
        Assert.That(ehTarget.Body.ExceptionHandlers.Any(h => h.HandlerType == ExceptionHandlerType.Catch && h.CatchType?.FullName == "System.InvalidOperationException"), Is.True);
        Assert.That(ehTarget.Body.ExceptionHandlers.Any(h => h.HandlerType == ExceptionHandlerType.Catch && h.CatchType?.FullName == "System.Exception"), Is.True);
        Assert.That(ehTarget.Body.Instructions.Any(i => i.OpCode.Code is Code.Leave or Code.Leave_S), Is.True);
    }

    [Test]
    public void Apply_PatchedTargetIl_ExecutesViaReflection()
    {
        using var fixture = ApplyFixture();
        Assert.That(fixture.Report.Errors, Is.Empty);

        string modCopy = Path.Combine(fixture.OutputDirectory, "FixtureMod.dll");
        File.Copy(Path.Combine(fixture.OutputDirectory, "mods", "FixtureMod.dll"), modCopy, overwrite: true);

        var loadContext = new PatchedAssemblyLoadContext();
        try
        {
            var targetAssembly = loadContext.LoadAssembly(fixture.OutputAssemblyPath);
            var modAssembly = loadContext.LoadAssembly(modCopy);

            var calculatorType = targetAssembly.GetType("FixtureTarget.Calculator", throwOnError: true)!;
            var calculator = Activator.CreateInstance(calculatorType)!;

            var add = calculatorType.GetMethod("Add", [typeof(int), typeof(int)])!;
            Assert.That(add.Invoke(calculator, [2, 3]), Is.EqualTo(15)); // (2+3+offset 5) + postfix ___offset 5
            Assert.That(add.Invoke(calculator, [0, 0]), Is.EqualTo(4)); // prefix skips original: -1, postfix runs (+5)

            var multiply = calculatorType.GetMethod("Multiply", BindingFlags.Public | BindingFlags.Static)!;
            Assert.That(multiply.Invoke(null, [2, 3]), Is.EqualTo(11)); // 6 + __0 + __1

            var compute = calculatorType.GetMethod("Compute", [typeof(int), typeof(int), typeof(int)])!;
            Assert.That(compute.Invoke(calculator, [1, 2, 3]), Is.EqualTo(12)); // 6 + 1+2+3
            var computeSingle = calculatorType.GetMethod("Compute", [typeof(int)])!;
            Assert.That(computeSingle.Invoke(calculator, [4]), Is.EqualTo(8));

            var branch = calculatorType.GetMethod("AddWithBranch", [typeof(int), typeof(int)])!;
            Assert.That(branch.Invoke(calculator, [-5, 1]), Is.EqualTo(-1));
            Assert.That(branch.Invoke(calculator, [2, 3]), Is.EqualTo(5));

            var ordered = calculatorType.GetMethod("Ordered", [typeof(int)])!;
            Assert.That(ordered.Invoke(calculator, [5]), Is.EqualTo(12)); // high priority (+1) then low priority (*2)

            var subtract = calculatorType.GetMethod("Subtract", [typeof(int), typeof(int)])!;
            Assert.That(subtract.Invoke(calculator, [10, 3]), Is.EqualTo(7));

            var methodLevel = calculatorType.GetMethod("MethodLevelTarget", [typeof(int)])!;
            Assert.That(methodLevel.Invoke(calculator, [10]), Is.EqualTo(11));

            var notify = calculatorType.GetMethod("Notify", [typeof(int)])!;
            notify.Invoke(calculator, [7]);

            var totalProperty = calculatorType.GetProperty("Total")!;
            totalProperty.SetValue(calculator, 5);
            Assert.That(totalProperty.GetValue(calculator), Is.EqualTo(6));

            var probeType = targetAssembly.GetType("FixtureTarget.Probe", throwOnError: true)!;
            var probe = Activator.CreateInstance(probeType)!;

            // __state: high-priority prefix writes 100, lower-priority ref prefix overwrites with value+1,
            // value prefix reads the latest state, postfix adds it to the result.
            var stateTarget = probeType.GetMethod("StateTarget", [typeof(int)])!;
            Assert.That(stateTarget.Invoke(probe, [5]), Is.EqualTo(56));
            var readPrefixType = modAssembly.GetType("FixtureMod.StateSharedPatch", throwOnError: true)!;
            Assert.That(readPrefixType.GetProperty("Observed")!.GetValue(null), Is.EqualTo(6));

            var stateSkip = probeType.GetMethod("StateSkipTarget", [typeof(int)])!;
            Assert.That(stateSkip.Invoke(probe, [5]), Is.EqualTo(105));

            var mismatch = probeType.GetMethod("MismatchTarget", [typeof(int)])!;
            Assert.That(mismatch.Invoke(probe, [5]), Is.EqualTo(5));

            var refArg = probeType.GetMethod("RefArgTarget", [typeof(int)])!;
            Assert.That(refArg.Invoke(probe, [5]), Is.EqualTo(12));

            var refParam = probeType.GetMethod("RefParamTarget", [typeof(int).MakeByRefType()])!;
            object?[] refParamArgs = [5];
            Assert.That(refParam.Invoke(probe, refParamArgs), Is.EqualTo(12));
            Assert.That(refParamArgs[0], Is.EqualTo(12));

            var multipleAttribute = probeType.GetMethod("MultipleAttributeTarget", [typeof(int)])!;
            Assert.That(multipleAttribute.Invoke(probe, [4]), Is.EqualTo(15));

            // Finalizer returning null swallows the exception and returns the default result.
            Assert.That(probeType.GetMethod("FinalizerThrow", [typeof(int)])!.Invoke(probe, [5]), Is.EqualTo(0));

            // Finalizer returning a replacement exception.
            var replaced = Assert.Throws<TargetInvocationException>(
                () => probeType.GetMethod("FinalizerReplace", [typeof(int)])!.Invoke(probe, [7]));
            Assert.That(replaced!.InnerException, Is.InstanceOf<InvalidOperationException>());
            Assert.That(replaced.InnerException!.Message, Is.EqualTo("replaced:original:7"));

            // Plain void finalizer runs cleanup and leaves the original exception in place (Harmony semantics on
            // plain and EH-containing targets alike).
            var voidFinalized = Assert.Throws<TargetInvocationException>(
                () => probeType.GetMethod("FinalizerVoid", [typeof(int)])!.Invoke(probe, [7]));
            Assert.That(voidFinalized!.InnerException, Is.InstanceOf<InvalidOperationException>());
            Assert.That(voidFinalized.InnerException!.Message, Is.EqualTo("void:7"));

            // Finalizer receives __state written by the prefix.
            var stateFinalized = Assert.Throws<TargetInvocationException>(
                () => probeType.GetMethod("FinalizerStateTarget", [typeof(int)])!.Invoke(probe, [7]));
            Assert.That(stateFinalized!.InnerException!.Message, Is.EqualTo("state=21;state-orig:7"));

            // Finalizer runs on success after the postfix and updates ref __result.
            Assert.That(probeType.GetMethod("FinalizerSuccess", [typeof(int)])!.Invoke(probe, [5]), Is.EqualTo(106));

            // Finalizer returning __exception rethrows the original exception.
            var passthrough = Assert.Throws<TargetInvocationException>(
                () => probeType.GetMethod("FinalizerPassthrough", [typeof(int)])!.Invoke(probe, [7]));
            Assert.That(passthrough!.InnerException, Is.InstanceOf<InvalidOperationException>());
            Assert.That(passthrough.InnerException!.Message, Is.EqualTo("pass:7"));

            // ref Exception __exception replacement in a void finalizer.
            var refReplaced = Assert.Throws<TargetInvocationException>(
                () => probeType.GetMethod("FinalizerRefExceptionTarget", [typeof(int)])!.Invoke(probe, [7]));
            Assert.That(refReplaced!.InnerException!.Message, Is.EqualTo("refreplaced:ref:7"));

            // Finalizers chain in priority order.
            var chained = Assert.Throws<TargetInvocationException>(
                () => probeType.GetMethod("FinalizerChainTarget", [typeof(int)])!.Invoke(probe, [7]));
            Assert.That(chained!.InnerException!.Message, Is.EqualTo("B:A:chain:7"));

            // Finalizer wrapping a branched method with multiple returns.
            var branchFinalized = probeType.GetMethod("FinalizerOnBranchTarget", [typeof(int)])!;
            Assert.That(branchFinalized.Invoke(probe, [-5]), Is.EqualTo(99));
            Assert.That(branchFinalized.Invoke(probe, [3]), Is.EqualTo(106));

            // EH target (existing try/catch) patched by the EH-aware finalizer wrapper still runs correctly.
            var ehTarget = probeType.GetMethod("EhTarget", [typeof(int)])!;
            Assert.That(ehTarget.Invoke(probe, [4]), Is.EqualTo(5));
            Assert.That(ehTarget.Invoke(probe, [-1]), Is.EqualTo(0));
        }
        finally
        {
            loadContext.Unload();
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }
    }

    [Test]
    public void Apply_TranspilerPatch_IsUnsupportedAndLeavesNoTranspilerCall()
    {
        using var fixture = ApplyFixture();

        var transpiler = fixture.Report.Unsupported.Single(e => e.Patch.SourceType == "FixtureMod.SubtractTranspilerPatch");
        Assert.That(transpiler.Patch.PatchKind, Is.EqualTo(PatchKind.Transpiler));
        Assert.That(transpiler.Reason, Does.Contain("transpiler").IgnoreCase);
        Assert.That(transpiler.Reason, Does.Contain("not supported").IgnoreCase);
        Assert.That(transpiler.OutputAssemblyPath, Is.Null);
        // The target signature is still resolved for the report/plan (so runtime lookup reports Unsupported,
        // not NotPlanned), while the transpiler itself is never injected.
        Assert.That(transpiler.ResolvedTargetMethod, Is.EqualTo("FixtureTarget.Calculator::Subtract(System.Int32,System.Int32)"));
        Assert.That(fixture.Report.Applied.Any(e => e.Patch.SourceType == "FixtureMod.SubtractTranspilerPatch"), Is.False);

        using var assembly = AssemblyDefinition.ReadAssembly(fixture.OutputAssemblyPath);
        var subtract = GetMethod(assembly.MainModule, "FixtureTarget.Calculator", "Subtract", 2);
        Assert.That(FixtureModCalls(subtract).Any(c => c.DeclaringType.Name == "SubtractTranspilerPatch"), Is.False);
    }

    [Test]
    public void Apply_ReportSerializesToJsonWithReasonsAndStringEnums()
    {
        using var fixture = ApplyFixture();
        var report = fixture.Report;

        string json = PatcherJson.Serialize(report);
        Assert.That(json, Does.Contain("\"applied\""));
        Assert.That(json, Does.Contain("\"skipped\""));
        Assert.That(json, Does.Contain("\"unsupported\""));
        Assert.That(json, Does.Contain("\"patchKind\": \"Transpiler\""));
        Assert.That(json, Does.Contain("\"reason\""));
        Assert.That(json, Does.Contain("\"dynamicCalls\""));

        var roundTripped = PatcherJson.Deserialize<PatchApplicationReport>(json);
        Assert.That(roundTripped, Is.Not.Null);
        Assert.That(roundTripped!.AppliedCount, Is.EqualTo(37));
        Assert.That(roundTripped.SkippedCount, Is.EqualTo(3));
        Assert.That(roundTripped.UnsupportedCount, Is.EqualTo(6));
        Assert.That(roundTripped.DynamicCalls, Has.Count.EqualTo(3));
        Assert.That(roundTripped.Applied.Any(e => e.Patch.PatchKind == PatchKind.Prefix), Is.True);
    }

    [Test]
    public void Apply_WithEmptyTargetDirectory_SkipsAllWithoutWritingOutput()
    {
        string workspace = TestPaths.CreateTempWorkspace();
        try
        {
            string targetDirectory = Path.Combine(workspace, "target");
            Directory.CreateDirectory(targetDirectory);
            string outputDirectory = Path.Combine(workspace, "out");

            var report = new PatchApplier().Apply(new PatchApplyOptions
            {
                ModAssemblyPaths = [TestPaths.FixtureModAssembly],
                TargetDirectories = [targetDirectory],
                OutputDirectory = outputDirectory,
            });

            Assert.That(report.Errors, Is.Empty);
            Assert.That(report.Applied, Is.Empty);
            Assert.That(report.UnsupportedCount, Is.EqualTo(3));
            Assert.That(report.SkippedCount, Is.EqualTo(43));
            Assert.That(report.TargetAssembliesWritten, Is.Empty);
            Assert.That(Directory.Exists(outputDirectory), Is.True);
            Assert.That(Directory.EnumerateFileSystemEntries(outputDirectory), Is.Empty);

            var missingAssembly = report.Skipped.Single(e => e.Patch.SourceType == "FixtureMod.MissingAssemblyPrefixPatch");
            Assert.That(missingAssembly.Reason, Does.Contain("GhostAssembly"));

            var reset = report.Skipped.Single(e => e.Patch.SourceType == "FixtureMod.ResetPrefixPatch");
            Assert.That(reset.Reason, Does.Contain("FixtureTarget.Calculator"));
        }
        finally
        {
            TestPaths.TryDeleteDirectory(workspace);
        }
    }

    [Test]
    public void Apply_MissingModAndTargetDirectory_ReportsErrorsWithoutThrowing()
    {
        string workspace = TestPaths.CreateTempWorkspace();
        try
        {
            string missingMod = Path.Combine(workspace, "missing.dll");
            string missingTarget = Path.Combine(workspace, "nope");
            string outputDirectory = Path.Combine(workspace, "out");

            var report = new PatchApplier().Apply(new PatchApplyOptions
            {
                ModAssemblyPaths = [missingMod],
                TargetDirectories = [missingTarget],
                OutputDirectory = outputDirectory,
            });

            Assert.That(report.Errors.Any(e => e.Contains("Mod assembly not found", StringComparison.Ordinal)), Is.True);
            Assert.That(report.Errors.Any(e => e.Contains("Target directory not found", StringComparison.Ordinal)), Is.True);
            Assert.That(report.Applied, Is.Empty);
            Assert.That(report.TargetAssembliesWritten, Is.Empty);
        }
        finally
        {
            TestPaths.TryDeleteDirectory(workspace);
        }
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

    private static MethodDefinition GetMethod(ModuleDefinition module, string typeName, string methodName, int parameterCount)
    {
        var type = module.GetType(typeName) ?? throw new AssertionException($"Type '{typeName}' was not found in '{module.Assembly.Name.Name}'.");
        var matches = type.Methods.Where(m => m.Name == methodName && m.Parameters.Count == parameterCount).ToList();
        if (matches.Count != 1)
        {
            throw new AssertionException($"Expected exactly one '{typeName}::{methodName}' with {parameterCount} parameter(s), found {matches.Count}.");
        }

        return matches[0];
    }

    private static List<int> CallIndices(MethodDefinition method, string declaringTypeName, string methodName)
    {
        var indices = new List<int>();
        var forwarders = ForwarderTargets.Value;
        for (int i = 0; i < method.Body.Instructions.Count; i++)
        {
            if (method.Body.Instructions[i].Operand is not MethodReference reference)
                continue;
            if (reference.DeclaringType.FullName == declaringTypeName && reference.Name == methodName)
            {
                indices.Add(i);
            }
            else if (reference.DeclaringType.FullName == "StardewMAPI.Nx.PatchForwarders" &&
                     forwarders.TryGetValue(reference.Name, out var target) &&
                     target.Type == declaringTypeName && target.Method == methodName)
            {
                indices.Add(i);
            }
        }

        return indices;
    }

    private static readonly Lazy<Dictionary<string, (string Type, string Method)>> ForwarderTargets = new(() =>
    {
        var map = new Dictionary<string, (string Type, string Method)>(StringComparer.Ordinal);
        string path = _patchedFixtureModPath is not null && File.Exists(_patchedFixtureModPath)
            ? _patchedFixtureModPath
            : TestPaths.FixtureModAssembly;
        using var assembly = AssemblyDefinition.ReadAssembly(path);
        var forwarderType = assembly.MainModule.Types.FirstOrDefault(t => t.FullName == "StardewMAPI.Nx.PatchForwarders");
        if (forwarderType is null)
            return map;
        foreach (var forwarder in forwarderType.Methods)
        {
            var call = forwarder.Body.Instructions.FirstOrDefault(i => i.OpCode.Code == Code.Call)?.Operand as MethodReference;
            if (call is not null)
                map[forwarder.Name] = (call.DeclaringType.FullName, call.Name);
        }

        return map;
    });

    private static List<MethodReference> FixtureModCalls(MethodDefinition method)
    {
        var references = new List<MethodReference>();
        foreach (var instruction in method.Body.Instructions)
        {
            if (instruction.Operand is MethodReference reference &&
                reference.DeclaringType.FullName.StartsWith("FixtureMod.", StringComparison.Ordinal))
            {
                references.Add(reference);
            }
        }

        return references;
    }

    private static List<int> RetIndices(MethodDefinition method)
    {
        var indices = new List<int>();
        for (int i = 0; i < method.Body.Instructions.Count; i++)
        {
            if (method.Body.Instructions[i].OpCode.Code == Code.Ret)
            {
                indices.Add(i);
            }
        }

        return indices;
    }

    private static List<string> DescribeInstructions(MethodDefinition method)
    {
        var result = new List<string>();
        foreach (var instruction in method.Body.Instructions)
        {
            string operand = instruction.Operand switch
            {
                null => "",
                Instruction target => "IL_" + target.Offset.ToString("x4", System.Globalization.CultureInfo.InvariantCulture),
                Instruction[] targets => "[" + string.Join(",", targets.Select(t => "IL_" + t.Offset.ToString("x4", System.Globalization.CultureInfo.InvariantCulture))) + "]",
                _ => instruction.Operand.ToString() ?? "",
            };
            result.Add(instruction.OpCode.Name + " " + operand);
        }

        return result;
    }
}
