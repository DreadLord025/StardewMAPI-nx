using Mono.Cecil;
using Mono.Cecil.Cil;
using StardewMAPI.Nx.Analyzer.Models;
using Xunit;

namespace StardewMAPI.Nx.Analyzer.Tests;

public sealed class AuditRegressionTests
{
    [Theory]
    [InlineData(".NETCoreApp,Version=v11.0")]
    [InlineData(".NETCoreApp,Version=v12.0")]
    public void Analyze_TargetFrameworkNewerThanRuntime_IsBlockedAndFlaggedOnFrameworkGate(string framework)
    {
        using var temp = new TemporaryDirectory();
        string path = TestSupport.MutateCopy(temp, TestSupport.CleanFixturePath, "newer", assembly =>
            TestSupport.SetTargetFramework(assembly, framework));

        var report = new ModAnalyzer().Analyze(path);

        Assert.NotEqual(CompatibilityLevel.Green, report.CompatibilityLevel);
        var issue = Assert.Single(report.Issues, candidate => candidate.Code == "TARGET_FRAMEWORK_NEWER_UNSUPPORTED");
        Assert.Equal(AnalysisGates.Framework, issue.Gate);
        Assert.Contains("newer", issue.Message, StringComparison.OrdinalIgnoreCase);
        var gates = report.Gates.ToDictionary(gate => gate.Gate, StringComparer.Ordinal);
        Assert.Equal(GateVerdict.Fail, gates[AnalysisGates.Framework].Verdict);
    }

    [Fact]
    public void Analyze_Net9Target_RemainsGreen()
    {
        var report = new ModAnalyzer().Analyze(TestSupport.CleanFixturePath);
        Assert.Equal(CompatibilityLevel.Green, report.CompatibilityLevel);
    }

    [Fact]
    public void Analyze_Net10Target_RemainsGreen()
    {
        using var temp = new TemporaryDirectory();
        string path = TestSupport.MutateCopy(temp, TestSupport.CleanFixturePath, "net10", assembly =>
            TestSupport.SetTargetFramework(assembly, ".NETCoreApp,Version=v10.0"));

        var report = new ModAnalyzer().Analyze(path);

        Assert.Equal(CompatibilityLevel.Green, report.CompatibilityLevel);
        Assert.DoesNotContain(report.Issues, issue => issue.Code == "TARGET_FRAMEWORK_NEWER_UNSUPPORTED");
    }

    [Fact]
    public void Analyze_HarmonyEnumeratorMethodType_IsReportedAsHarmonyError()
    {
        string path = typeof(AuditHarmonyFixture.EnumeratorPatch).Assembly.Location;
        var report = new ModAnalyzer().Analyze(path);

        var patch = report.HarmonyPatches.Single(candidate => candidate.PatchType == "AuditHarmonyFixture.EnumeratorPatch");
        Assert.Equal("Enumerator", patch.TargetMethodType);
        Assert.Contains(report.Issues, issue => issue.Code == "HARMONY_METHOD_TYPE_UNSUPPORTED"
            && issue.Severity == IssueSeverity.Error
            && issue.Gate == AnalysisGates.Harmony);
        Assert.NotEqual(CompatibilityLevel.Green, report.CompatibilityLevel);
    }

    [Fact]
    public void Analyze_OpenGenericGetApiWithoutClosedInstantiation_IsDeferredNotUnresolvedError()
    {
        using var temp = new TemporaryDirectory();
        string path = TestSupport.MutateCopy(temp, TestSupport.GenericApiFixturePath, "open-generic", assembly =>
        {
            ModuleDefinition module = assembly.MainModule;
            TypeDefinition external = module.GetType("GenericApiFixture.ExternalIntegration")!;
            module.Types.Remove(external);
            MethodDefinition entry = module.GetType("GenericApiFixture.ModEntry")!.Methods.Single(method => method.Name == "Entry");
            entry.Body.Instructions.Clear();
            entry.Body.Variables.Clear();
            ILProcessor il = entry.Body.GetILProcessor();
            il.Emit(OpCodes.Ret);
        });

        var report = new ModAnalyzer().Analyze(path);

        Assert.DoesNotContain(report.Issues, issue => issue.Code == "API_PROXY_INTERFACE_UNRESOLVED" && issue.Severity == IssueSeverity.Error);
        Assert.DoesNotContain(report.ApiProxyRequests, request => request.Interface == "TApi");
        Assert.NotEqual(CompatibilityLevel.Red, report.CompatibilityLevel);
    }

    [Fact]
    public void Analyze_StringsMentioningFrameworks_DoNotRaiseUsesWarnings()
    {
        using var temp = new TemporaryDirectory();
        string path = TestSupport.MutateCopy(temp, TestSupport.CleanFixturePath, "mentions", assembly =>
        {
            TypeDefinition type = assembly.MainModule.GetType("CleanModFixture.CleanModEntry")!;
            var method = new MethodDefinition("Mention", MethodAttributes.Private | MethodAttributes.Static, assembly.MainModule.TypeSystem.Void);
            ILProcessor il = method.Body.GetILProcessor();
            il.Emit(OpCodes.Ldstr, "Install SpaceCore or Content Patcher (PyTK) for extra features");
            il.Emit(OpCodes.Pop);
            il.Emit(OpCodes.Ret);
            type.Methods.Add(method);
        });

        var report = new ModAnalyzer().Analyze(path);

        Assert.DoesNotContain(report.Issues, issue => issue.Code is "USES_CONTENT_PATCHER" or "USES_SPACECORE" or "USES_PYTK");
        Assert.False(report.UsesContentPatcher);
        Assert.False(report.UsesSpaceCore);
        Assert.False(report.UsesPyTK);
        Assert.Equal(CompatibilityLevel.Green, report.CompatibilityLevel);
    }

    [Fact]
    public void Analyze_TwoStringHarmonyPatch_AndTargetMethodProviders_ResolveTargets()
    {
        string path = typeof(AuditHarmonyFixture.TwoStringPatch).Assembly.Location;
        var report = new ModAnalyzer().Analyze(path);

        var twoString = report.HarmonyPatches.Single(patch => patch.PatchType == "AuditHarmonyFixture.TwoStringPatch");
        Assert.Equal("AuditHarmonyFixture.Target", twoString.TargetType);
        Assert.Equal("Run", twoString.TargetMethod);

        var targetMethods = report.HarmonyPatches.Where(patch => patch.PatchType == "AuditHarmonyFixture.TargetMethodsPatch").ToList();
        Assert.Equal(2, targetMethods.Count);
        Assert.All(targetMethods, patch => Assert.Equal("AuditHarmonyFixture.Target", patch.TargetType));
        Assert.Contains(targetMethods, patch => patch.TargetMethod == "Run");
        Assert.Contains(targetMethods, patch => patch.TargetMethod == "Other");

        var targetMethod = Assert.Single(report.HarmonyPatches, patch => patch.PatchType == "AuditHarmonyFixture.TargetMethodPatch");
        Assert.Equal("AuditHarmonyFixture.Target", targetMethod.TargetType);
        Assert.Equal("Other", targetMethod.TargetMethod);

        Assert.DoesNotContain(report.Issues, issue =>
            issue.Code == "HARMONY_PATCH_TARGET_UNKNOWN"
            && (issue.Message.Contains("AuditHarmonyFixture.", StringComparison.Ordinal)));
    }

    [Fact]
    public void Analyze_SystemDrawingCommon_IsFlaggedAsUnsupportedApi()
    {
        using var temp = new TemporaryDirectory();
        string path = TestSupport.MutateCopy(temp, TestSupport.CleanFixturePath, "drawing", assembly =>
        {
            ModuleDefinition module = assembly.MainModule;
            var reference = new AssemblyNameReference("System.Drawing.Common", new Version(7, 0, 0, 0));
            module.AssemblyReferences.Add(reference);
            var bitmapType = new TypeReference("System.Drawing", "Bitmap", module, reference);
            TypeDefinition type = module.GetType("CleanModFixture.CleanModEntry")!;
            type.Fields.Add(new FieldDefinition("BitmapField", FieldAttributes.Private | FieldAttributes.Static, bitmapType));
        });

        var report = new ModAnalyzer().Analyze(path);

        Assert.Contains(report.UnsupportedApis, usage => usage.Api == "System.Drawing.Common");
        Assert.Contains(report.Issues, issue => issue.Code == "UNSUPPORTED_SYSTEM_DRAWING" && issue.Gate == AnalysisGates.UnsupportedApi);
        Assert.NotEqual(CompatibilityLevel.Green, report.CompatibilityLevel);
    }

    [Fact]
    public void Analyze_SystemDrawingPrimitives_RemainsAllowed()
    {
        using var temp = new TemporaryDirectory();
        string path = TestSupport.MutateCopy(temp, TestSupport.CleanFixturePath, "drawing-primitives", assembly =>
        {
            ModuleDefinition module = assembly.MainModule;
            var reference = new AssemblyNameReference("System.Drawing.Primitives", new Version(9, 0, 0, 0));
            module.AssemblyReferences.Add(reference);
            var rectangleType = new TypeReference("System.Drawing", "Rectangle", module, reference);
            var translatorType = new TypeReference("System.Drawing", "ColorTranslator", module, reference);
            var systemColorsType = new TypeReference("System.Drawing", "SystemColors", module, reference);
            TypeDefinition type = module.GetType("CleanModFixture.CleanModEntry")!;
            type.Fields.Add(new FieldDefinition("Bounds", FieldAttributes.Private | FieldAttributes.Static, rectangleType));
            type.Fields.Add(new FieldDefinition("Translator", FieldAttributes.Private | FieldAttributes.Static, translatorType));
            type.Fields.Add(new FieldDefinition("Colors", FieldAttributes.Private | FieldAttributes.Static, systemColorsType));
        });

        var report = new ModAnalyzer().Analyze(path);

        Assert.DoesNotContain(report.UnsupportedApis, usage => usage.Api == "System.Drawing.Common");
        Assert.DoesNotContain(report.Issues, issue => issue.Code == "UNSUPPORTED_SYSTEM_DRAWING");
        Assert.Equal(CompatibilityLevel.Green, report.CompatibilityLevel);
    }
}
