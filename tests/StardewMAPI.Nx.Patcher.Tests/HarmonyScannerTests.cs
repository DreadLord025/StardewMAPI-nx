using NUnit.Framework;

namespace StardewMAPI.Nx.Patcher.Tests;

[TestFixture]
public sealed class HarmonyScannerTests
{
    private AssemblyScanResult _scan = null!;

    [OneTimeSetUp]
    public void ScanFixtureMod()
    {
        Assert.That(File.Exists(TestPaths.FixtureModAssembly), Is.True, $"Fixture mod not found at {TestPaths.FixtureModAssembly}");
        _scan = new HarmonyScanner().ScanAssembly(TestPaths.FixtureModAssembly);
    }

    private HarmonyPatchInfo Patch(string sourceType, string sourceMethod) =>
        _scan.Patches.Single(p => p.SourceType == "FixtureMod." + sourceType && p.SourceMethod == sourceMethod);

    [Test]
    public void Scan_FindsAllFixturePatchMethods()
    {
        Assert.That(_scan.AssemblyName, Is.EqualTo("FixtureMod"));
        Assert.That(Path.GetFullPath(_scan.AssemblyPath), Is.EqualTo(Path.GetFullPath(TestPaths.FixtureModAssembly)));
        Assert.That(_scan.Patches, Has.Count.EqualTo(46));
        Assert.That(_scan.DynamicCalls, Has.Count.EqualTo(3));
        Assert.That(_scan.Warnings, Is.Empty);
    }

    [Test]
    public void Scan_RecordsStateExceptionFinalizerAndMultipleAttributeMetadata()
    {
        var state = Patch("StateSharedPatch", "Prefix");
        Assert.That(state.ArgumentNames, Is.EqualTo(new[] { "__state" }));
        Assert.That(state.PatchParameterTypes, Is.EqualTo(new[] { "System.Int32&" }));
        Assert.That(state.Priority, Is.EqualTo(600));

        var stateRead = Patch("StateSharedPatch", "ReadPrefix");
        Assert.That(stateRead.ArgumentNames, Is.EqualTo(new[] { "__state" }));
        Assert.That(stateRead.PatchParameterTypes, Is.EqualTo(new[] { "System.Int32" }));

        var finalizer = Patch("FinalizerReplacePatch", "Finalizer");
        Assert.That(finalizer.PatchKind, Is.EqualTo(PatchKind.Finalizer));
        Assert.That(finalizer.PatchReturnType, Is.EqualTo("System.Exception"));
        Assert.That(finalizer.ArgumentNames, Is.EqualTo(new[] { "__exception" }));

        var stateFinalizer = Patch("FinalizerStatePatch", "Finalizer");
        Assert.That(stateFinalizer.PatchKind, Is.EqualTo(PatchKind.Finalizer));
        Assert.That(stateFinalizer.PatchReturnType, Is.EqualTo("System.Exception"));
        Assert.That(stateFinalizer.ArgumentNames, Is.EqualTo(new[] { "__exception", "__state" }));

        var voidFinalizer = Patch("FinalizerVoidPatch", "Finalizer");
        Assert.That(voidFinalizer.PatchReturnType, Is.EqualTo("System.Void"));

        var multiple = Patch("MultipleAttributePostfix", "Postfix");
        Assert.That(multiple.TargetTypeName, Is.EqualTo("FixtureTarget.Probe"));
        Assert.That(multiple.TargetMethodName, Is.EqualTo("MultipleAttributeTarget"));
        Assert.That(multiple.TargetAssembly, Is.EqualTo("FixtureTarget"));
        Assert.That(multiple.TargetAssemblyQualifiedName, Is.EqualTo("FixtureTarget.Probe, FixtureTarget"));
    }

    [Test]
    public void Scan_MethodLevelHarmonyPatch_IsMergedWithPatchKind()
    {
        var patch = Patch("MethodLevelPatch", "Prefix");

        Assert.That(patch.PatchKind, Is.EqualTo(PatchKind.Prefix));
        Assert.That(patch.TargetTypeName, Is.EqualTo("FixtureTarget.Calculator"));
        Assert.That(patch.TargetAssembly, Is.EqualTo("FixtureTarget"));
        Assert.That(patch.TargetMethodName, Is.EqualTo("MethodLevelTarget"));
        Assert.That(patch.ParameterNames, Is.EqualTo(new[] { "value" }));
        Assert.That(patch.ArgumentNames, Is.Empty);
    }

    [Test]
    public void Scan_ClassLevelHarmonyPatch_MergesTargetMetadataAndArguments()
    {
        var patch = Patch("AddPrefixPatch", "Prefix");

        Assert.That(patch.SourceAssembly, Is.EqualTo("FixtureMod"));
        Assert.That(patch.SourceAssemblyPath, Is.EqualTo(Path.GetFullPath(TestPaths.FixtureModAssembly)));
        Assert.That(patch.PatchKind, Is.EqualTo(PatchKind.Prefix));
        Assert.That(patch.PatchMethodIsStatic, Is.True);
        Assert.That(patch.Priority, Is.EqualTo(400));
        Assert.That(patch.Category, Is.EqualTo("fixture-category"));
        Assert.That(patch.TargetTypeName, Is.EqualTo("FixtureTarget.Calculator"));
        Assert.That(patch.TargetAssembly, Is.EqualTo("FixtureTarget"));
        Assert.That(patch.TargetAssemblyQualifiedName, Is.EqualTo("FixtureTarget.Calculator, FixtureTarget"));
        Assert.That(patch.TargetMethodName, Is.EqualTo("Add"));
        Assert.That(patch.TargetMethodType, Is.EqualTo("Normal"));
        Assert.That(patch.TargetParameterTypes, Is.Empty);
        Assert.That(patch.PatchReturnType, Is.EqualTo("System.Boolean"));
        Assert.That(patch.ParameterNames, Is.EqualTo(new[] { "__instance", "a", "b", "__result" }));
        Assert.That(patch.PatchParameterTypes, Is.EqualTo(new[] { "FixtureTarget.Calculator", "System.Int32", "System.Int32", "System.Int32&" }));
        Assert.That(patch.ArgumentNames, Is.EquivalentTo(new[] { "__instance", "__result" }));
        Assert.That(patch.OriginalInstructions, Is.Not.Empty);
        Assert.That(patch.OriginalInstructions.Any(i => i.Contains("ret", StringComparison.Ordinal)), Is.True);
    }

    [Test]
    public void Scan_PostfixWithPriorityAndPrivateFieldArgument()
    {
        var patch = Patch("AddPostfixPatch", "Postfix");

        Assert.That(patch.PatchKind, Is.EqualTo(PatchKind.Postfix));
        Assert.That(patch.Priority, Is.EqualTo(500));
        Assert.That(patch.Category, Is.Null);
        Assert.That(patch.TargetMethodName, Is.EqualTo("Add"));
        Assert.That(patch.PatchReturnType, Is.EqualTo("System.Void"));
        Assert.That(patch.ParameterNames, Is.EqualTo(new[] { "__instance", "___offset", "__result", "a", "b" }));
        Assert.That(patch.ArgumentNames, Is.EquivalentTo(new[] { "__instance", "___offset", "__result" }));
    }

    [Test]
    public void Scan_TargetParameterTypesAndPositionalArguments()
    {
        var compute = Patch("ComputeThreePostfixPatch", "Postfix");
        Assert.That(compute.TargetMethodName, Is.EqualTo("Compute"));
        Assert.That(compute.TargetParameterTypes, Is.EqualTo(new[] { "System.Int32", "System.Int32", "System.Int32" }));

        var multiply = Patch("MultiplyPostfixPatch", "Postfix");
        Assert.That(multiply.TargetMethodName, Is.EqualTo("Multiply"));
        Assert.That(multiply.TargetParameterTypes, Is.Empty);
        Assert.That(multiply.ArgumentNames, Is.EquivalentTo(new[] { "__result", "__0", "__1" }));
    }

    [Test]
    public void Scan_TypeNameVariants_AreParsed()
    {
        var reset = Patch("ResetPrefixPatch", "Prefix");
        Assert.That(reset.TargetTypeName, Is.EqualTo("FixtureTarget.Calculator"));
        Assert.That(reset.TargetAssembly, Is.Null);
        Assert.That(reset.TargetAssemblyQualifiedName, Is.Null);
        Assert.That(reset.TargetMethodName, Is.EqualTo("Reset"));

        // Single-string [HarmonyPatch("Subtract")] is a method name (HarmonyPatch(string methodName)),
        // merged with the class-level declaring type.
        var typeNameOnly = Patch("TypeNameOnlyPrefixPatch", "Subtract");
        Assert.That(typeNameOnly.TargetTypeName, Is.EqualTo("FixtureTarget.Calculator"));
        Assert.That(typeNameOnly.TargetMethodName, Is.EqualTo("Subtract"));

        var missingAssembly = Patch("MissingAssemblyPrefixPatch", "Prefix");
        Assert.That(missingAssembly.TargetTypeName, Is.EqualTo("Some.Ghost.Type"));
        Assert.That(missingAssembly.TargetAssembly, Is.EqualTo("GhostAssembly"));
        Assert.That(missingAssembly.TargetAssemblyQualifiedName, Is.EqualTo("Some.Ghost.Type, GhostAssembly"));
        Assert.That(missingAssembly.TargetMethodName, Is.EqualTo("Method"));
    }

    [Test]
    public void Scan_RecognisesAllPatchKindsAndInstanceMethods()
    {
        Assert.That(Patch("SubtractTranspilerPatch", "Transpiler").PatchKind, Is.EqualTo(PatchKind.Transpiler));
        Assert.That(Patch("NegateFinalizerPatch", "Finalizer").PatchKind, Is.EqualTo(PatchKind.Finalizer));
        Assert.That(Patch("NegateInstancePrefixPatch", "Prefix").PatchMethodIsStatic, Is.False);
        Assert.That(Patch("NegateStatePrefixPatch", "Prefix").ArgumentNames, Is.EqualTo(new[] { "__state" }));
        Assert.That(Patch("NegateMissingFieldPrefixPatch", "Prefix").ArgumentNames, Is.EqualTo(new[] { "___doesNotExist" }));

        var getter = Patch("TotalGetterPostfixPatch", "Postfix");
        Assert.That(getter.TargetMethodName, Is.EqualTo("Total"));
        Assert.That(getter.TargetMethodType, Is.EqualTo("Getter"));
        Assert.That(getter.TargetTypeName, Is.EqualTo("FixtureTarget.Calculator"));
    }

    [Test]
    public void Scan_DetectsDynamicHarmonyCalls()
    {
        Assert.That(_scan.DynamicCalls.Select(c => c.Api), Is.EquivalentTo(new[] { "Patch", "PatchAll", "UnpatchAll" }));
        Assert.That(_scan.DynamicCalls.Select(c => c.SourceType).Distinct(), Is.EqualTo(new[] { "FixtureMod.DynamicPatchCalls" }));
        Assert.That(_scan.DynamicCalls.Select(c => c.SourceMethod).Distinct(), Is.EqualTo(new[] { "ApplyDynamic" }));
        Assert.That(_scan.DynamicCalls.All(c => !c.Supported), Is.True);
        Assert.That(_scan.DynamicCalls.All(c => c.Reason.Length > 0), Is.True);

        var patchCall = _scan.DynamicCalls.Single(c => c.Api == "Patch");
        Assert.That(patchCall.TargetHint, Is.EqualTo("Untouched"));
        Assert.That(patchCall.Instruction, Does.Contain("HarmonyLib.Harmony::Patch"));
        Assert.That(patchCall.MethodSignature, Does.Contain("HarmonyLib.Harmony::Patch"));
    }

    [Test]
    public void ScanMany_AndJson_RoundTrip()
    {
        var scanner = new HarmonyScanner();
        var result = scanner.Scan(new[] { TestPaths.FixtureModAssembly });

        Assert.That(result.Assemblies, Has.Count.EqualTo(1));
        Assert.That(result.PatchCount, Is.EqualTo(46));
        Assert.That(result.DynamicCallCount, Is.EqualTo(3));

        string json = PatcherJson.Serialize(result);
        Assert.That(json, Does.Contain("\"patchKind\": \"Prefix\""));
        Assert.That(json, Does.Contain("\"patchKind\": \"Transpiler\""));
        Assert.That(json, Does.Contain("\"argumentNames\""));
        Assert.That(json, Does.Contain("\"dynamicCalls\""));
        Assert.That(json, Does.Contain("\"originalInstructions\""));

        var roundTripped = PatcherJson.Deserialize<PatchScanResult>(json);
        Assert.That(roundTripped, Is.Not.Null);
        Assert.That(roundTripped!.PatchCount, Is.EqualTo(46));
        Assert.That(roundTripped.DynamicCallCount, Is.EqualTo(3));
        Assert.That(roundTripped.Assemblies[0].Patches.Any(p => p.PatchKind == PatchKind.Transpiler), Is.True);
    }

    [Test]
    public void ScanAssembly_MissingFile_ThrowsFileNotFound()
    {
        Assert.Throws<FileNotFoundException>(() => new HarmonyScanner().ScanAssembly(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"), "missing.dll")));
    }
}
