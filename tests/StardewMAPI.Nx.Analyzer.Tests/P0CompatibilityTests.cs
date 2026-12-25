using Mono.Cecil;
using StardewMAPI.Nx.Analyzer.Models;
using Xunit;

namespace StardewMAPI.Nx.Analyzer.Tests;

public sealed class P0CompatibilityTests
{
    [Fact]
    public void Analyze_Without0HarmonyBesideMod_ResolvesHarmonyStubAndScansPatches()
    {
        using var temporary = new TemporaryDirectory();
        var directory = Path.Combine(temporary.Path, "NoHarmony");
        var dllPath = TestSupport.CopyDllToDirectory(directory, TestSupport.RichFixturePath);
        Assert.False(File.Exists(Path.Combine(directory, "0Harmony.dll")));

        var report = new ModAnalyzer().Analyze(dllPath);

        Assert.DoesNotContain(report.Issues, issue => issue.Code == "ANALYSIS_FAILED");
        Assert.True(report.IsSmapiMod);
        Assert.Equal(4, report.HarmonyPatches.Count);
        var customTranspiler = report.HarmonyPatches.Single(patch => patch.PatchMethod == "TranspileOther");
        Assert.Equal(HarmonyPatchKind.Transpiler, customTranspiler.Kind);
        Assert.Equal(3, report.DynamicHarmonyCalls.Count);
        Assert.Contains(report.Issues, issue => issue.Code == "DYNAMIC_CODE" && issue.Severity == IssueSeverity.Error);
    }

    [Fact]
    public void Analyze_InternalConcreteModEntry_IsAcceptedLikeSmapi()
    {
        using var temporary = new TemporaryDirectory();
        var dllPath = TestSupport.MutateCopy(
            temporary,
            TestSupport.CleanFixturePath,
            "internal-entry",
            assembly =>
            {
                var type = assembly.MainModule.GetType("CleanModFixture.CleanModEntry");
                type.Attributes = (type.Attributes & ~TypeAttributes.VisibilityMask) | TypeAttributes.NotPublic;
            });

        var report = new ModAnalyzer().Analyze(dllPath);

        Assert.Equal(CompatibilityLevel.Green, report.CompatibilityLevel);
        Assert.Equal(GateVerdict.Pass, report.Verdict);
        Assert.Equal(BakeDecision.Bakeable, report.BakeDecision);
        Assert.DoesNotContain(report.Issues, issue => issue.Code == "NO_PUBLIC_MOD_TYPE");
        var modType = Assert.Single(report.ModTypes);
        Assert.Equal("CleanModFixture.CleanModEntry", modType.FullName);
        Assert.False(modType.IsPublic);
        Assert.Equal("CleanModFixture.CleanModEntry", report.EntryType);
    }

    [Fact]
    public void Analyze_MultipleConcreteModEntries_VisibilityIgnored()
    {
        using var temporary = new TemporaryDirectory();
        var dllPath = TestSupport.MutateCopy(
            temporary,
            TestSupport.CleanFixturePath,
            "two-entries",
            assembly =>
            {
                var module = assembly.MainModule;
                var existing = module.GetType("CleanModFixture.CleanModEntry");
                var extra = new TypeDefinition(
                    "CleanModFixture",
                    "SecondInternalEntry",
                    TypeAttributes.NotPublic | TypeAttributes.Class | TypeAttributes.BeforeFieldInit,
                    existing.BaseType);
                module.Types.Add(extra);
            });

        var report = new ModAnalyzer().Analyze(dllPath);

        Assert.Equal(CompatibilityLevel.Red, report.CompatibilityLevel);
        var issue = Assert.Single(report.Issues, candidate => candidate.Code == "MULTIPLE_MOD_TYPES");
        Assert.Equal(IssueSeverity.Error, issue.Severity);
        Assert.Equal(AnalysisGates.ModEntry, issue.Gate);
        Assert.Contains("CleanModFixture.CleanModEntry", issue.Message, StringComparison.Ordinal);
        Assert.Contains("CleanModFixture.SecondInternalEntry", issue.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(report.Issues, candidate => candidate.Code == "NO_PUBLIC_MOD_TYPE");
    }

    [Fact]
    public void Analyze_AbstractAndGenericModSubclasses_AreNotEntryCandidates()
    {
        using var temporary = new TemporaryDirectory();
        var dllPath = TestSupport.MutateCopy(
            temporary,
            TestSupport.CleanFixturePath,
            "abstract-generic-subclasses",
            assembly =>
            {
                var module = assembly.MainModule;
                var existing = module.GetType("CleanModFixture.CleanModEntry");

                var abstractType = new TypeDefinition(
                    "CleanModFixture",
                    "AbstractModEntry",
                    TypeAttributes.Public | TypeAttributes.Abstract | TypeAttributes.Class | TypeAttributes.BeforeFieldInit,
                    existing.BaseType);
                module.Types.Add(abstractType);

                var genericType = new TypeDefinition(
                    "CleanModFixture",
                    "GenericModEntry`1",
                    TypeAttributes.Public | TypeAttributes.Class | TypeAttributes.BeforeFieldInit,
                    existing.BaseType);
                genericType.GenericParameters.Add(new GenericParameter("T", genericType));
                module.Types.Add(genericType);
            });

        var report = new ModAnalyzer().Analyze(dllPath);

        Assert.Equal(CompatibilityLevel.Green, report.CompatibilityLevel);
        Assert.DoesNotContain(report.Issues, issue => issue.Code is "NO_PUBLIC_MOD_TYPE" or "MULTIPLE_MOD_TYPES");
        Assert.Equal("CleanModFixture.CleanModEntry", report.EntryType);
        Assert.Equal(3, report.ModTypes.Count);
        Assert.Equal(1, report.ModTypes.Count(type => type.IsGeneric == false && type.IsAbstract));
        Assert.Contains(report.ModTypes, type => type.FullName.EndsWith("GenericModEntry`1", StringComparison.Ordinal) && type.IsGeneric);
    }

    [Fact]
    public void Analyze_DynamicMethodOnly_IsInfoHandledByJitConduit_ButTypeBuilderStaysError()
    {
        using var temporary = new TemporaryDirectory();
        var dynamicMethodPath = TestSupport.MutateCopy(
            temporary,
            TestSupport.CleanFixturePath,
            "dynamic-method-only",
            assembly =>
            {
                var module = assembly.MainModule;
                var entry = module.GetType("CleanModFixture.CleanModEntry");
                entry.Fields.Add(new FieldDefinition(
                    "_emit",
                    FieldAttributes.Private | FieldAttributes.Static,
                    module.ImportReference(typeof(System.Reflection.Emit.DynamicMethod))));
            });
        var dynamicMethodReport = new ModAnalyzer().Analyze(dynamicMethodPath);
        Assert.Equal(CompatibilityLevel.Green, dynamicMethodReport.CompatibilityLevel);
        Assert.True(dynamicMethodReport.UsesDynamicMethod);
        Assert.False(dynamicMethodReport.UsesTypeBuilder);
        Assert.False(dynamicMethodReport.UsesAssemblyBuilder);
        var info = Assert.Single(dynamicMethodReport.Issues, issue => issue.Code == "DYNAMIC_CODE");
        Assert.Equal(IssueSeverity.Info, info.Severity);
        Assert.Contains("aot-jit-shim", info.Message, StringComparison.Ordinal);

        var typeBuilderPath = TestSupport.MutateCopy(
            temporary,
            TestSupport.CleanFixturePath,
            "type-builder",
            assembly =>
            {
                var module = assembly.MainModule;
                var entry = module.GetType("CleanModFixture.CleanModEntry");
                entry.Fields.Add(new FieldDefinition(
                    "_types",
                    FieldAttributes.Private | FieldAttributes.Static,
                    module.ImportReference(typeof(System.Reflection.Emit.TypeBuilder))));
            });
        var typeBuilderReport = new ModAnalyzer().Analyze(typeBuilderPath);
        Assert.Equal(CompatibilityLevel.Red, typeBuilderReport.CompatibilityLevel);
        Assert.True(typeBuilderReport.UsesTypeBuilder);
        var error = Assert.Single(typeBuilderReport.Issues, issue => issue.Code == "DYNAMIC_CODE");
        Assert.Equal(IssueSeverity.Error, error.Severity);
        Assert.Contains("TypeBuilder", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Analyze_EmitMetadataFixture_IsWarningNotRealDynamicCode()
    {
        var report = new ModAnalyzer().Analyze(TestSupport.EmitMetadataFixturePath);

        Assert.Equal(CompatibilityLevel.Amber, report.CompatibilityLevel);
        Assert.Equal(GateVerdict.Warn, report.Verdict);
        Assert.False(report.UsesReflectionEmit);
        Assert.True(report.UsesReflectionEmitTypeReferences);
        Assert.DoesNotContain(report.Issues, issue => issue.Code == "DYNAMIC_CODE");
        var issue = Assert.Single(report.Issues, candidate => candidate.Code == "DYNAMIC_CODE_ILGENERATION_ONLY");
        Assert.Equal(IssueSeverity.Warning, issue.Severity);
        Assert.Equal(AnalysisGates.DynamicCode, issue.Gate);
        Assert.Equal(GateVerdict.Warn, report.Gates.Single(gate => gate.Gate == AnalysisGates.DynamicCode).Verdict);
    }

    [Fact]
    public void Analyze_CrossModApiInterface_IsResolvedFromSiblingMod()
    {
        using var temporary = new TemporaryDirectory();
        var root = Path.Combine(temporary.Path, "ModSet");
        var consumerDirectory = Path.Combine(root, "Consumer");
        var providerDirectory = Path.Combine(root, "Provider");
        var consumerDll = TestSupport.CopyDllToDirectory(consumerDirectory, TestSupport.GenericApiFixturePath);
        TestSupport.CopyDllToDirectory(providerDirectory, TestSupport.ContractsAssemblyPath);
        TestSupport.WriteManifest(
            consumerDirectory,
            """
            {
              "Name": "Generic API Consumer",
              "Author": "Tester",
              "Version": "1.0.0",
              "UniqueID": "Tester.GenericApiConsumer",
              "EntryDll": "GenericApiFixture.dll"
            }
            """);
        TestSupport.WriteManifest(
            providerDirectory,
            """
            {
              "Name": "Gate Contracts Provider",
              "Author": "Tester",
              "Version": "1.0.0",
              "UniqueID": "Tester.GateContractsProvider",
              "EntryDll": "GateContracts.dll"
            }
            """);

        var report = new ModAnalyzer().Analyze(consumerDll);

        Assert.Equal(CompatibilityLevel.Green, report.CompatibilityLevel);
        Assert.Equal(GateVerdict.Pass, report.Verdict);
        Assert.DoesNotContain(report.Issues, issue => issue.Code.StartsWith("API_PROXY_", StringComparison.Ordinal) && issue.Severity != IssueSeverity.Info);
        var request = Assert.Single(report.ApiProxyRequests);
        Assert.Equal("GateContracts.IExternalGateApi", request.Interface);
        Assert.Equal("Gate.ContractsMod", request.TargetUniqueId);
        Assert.Equal("GenericApiFixture.BaseIntegration`1", request.CallerType);
        Assert.Equal("GetValidatedApi", request.CallerMethod);
        Assert.True(request.Resolved);
        Assert.True(request.IsInterface);
        Assert.True(request.IsPublic);
        Assert.True(request.ProxySupported);
        Assert.Equal("GateContracts", request.InterfaceAssembly);
        Assert.DoesNotContain(report.Issues, issue => issue.Code == "MISSING_ASSEMBLY_DEPENDENCY");
    }

    [Fact]
    public void Analyze_CrossModApiInterfaceWithoutProvider_RemainsUnresolved()
    {
        using var temporary = new TemporaryDirectory();
        var root = Path.Combine(temporary.Path, "ModSet");
        var consumerDirectory = Path.Combine(root, "Consumer");
        var consumerDll = TestSupport.CopyDllToDirectory(consumerDirectory, TestSupport.GenericApiFixturePath);

        var report = new ModAnalyzer().Analyze(consumerDll);

        Assert.Contains(report.Issues, issue => issue.Code == "API_PROXY_INTERFACE_UNRESOLVED" && issue.Severity == IssueSeverity.Error);
        Assert.Contains(report.Issues, issue => issue.Code == "MISSING_ASSEMBLY_DEPENDENCY"
            && issue.Message.Contains("GateContracts", StringComparison.Ordinal));
        Assert.Equal(CompatibilityLevel.Red, report.CompatibilityLevel);
    }
}
