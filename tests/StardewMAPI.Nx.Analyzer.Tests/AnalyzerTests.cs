using StardewMAPI.Nx.Analyzer.Models;
using Xunit;

namespace StardewMAPI.Nx.Analyzer.Tests;

public sealed class AnalyzerTests
{
    private static readonly string RichFixturePath = typeof(TestModFixture.ModEntry).Assembly.Location;
    private static readonly string CleanFixturePath = typeof(CleanModFixture.CleanModEntry).Assembly.Location;

    [Fact]
    public void Analyze_RichModFixture_DetectsRequiredFindings()
    {
        var report = new ModAnalyzer().Analyze(RichFixturePath);

        Assert.Equal("TestModFixture", report.AssemblyName);
        Assert.NotNull(report.TargetFrameworkAttribute);
        Assert.Contains("NETCoreApp", report.TargetFrameworkAttribute);
        Assert.True(report.IsSmapiMod);
        Assert.True(report.ReferencesSmapi);
        Assert.Contains("StardewModdingAPI", report.ReferencedAssemblies);
        Assert.Contains("0Harmony", report.ReferencedAssemblies);

        var modType = Assert.Single(report.ModTypes);
        Assert.Equal("TestModFixture.ModEntry", modType.FullName);
        Assert.Equal("StardewModdingAPI.Mod", modType.BaseType);
        Assert.True(modType.IsPublic);
        Assert.False(modType.IsAbstract);
        Assert.True(modType.HasEntryMethod);
        Assert.True(modType.HasStaticConstructor);
        Assert.NotNull(modType.EntryMethodSignature);

        Assert.True(report.HasEntryMethod);
        Assert.Equal("TestModFixture.ModEntry", report.EntryType);
        Assert.NotNull(report.EntryMethod);
        Assert.Contains("Entry", report.EntryMethod);

        Assert.Equal(4, report.HarmonyPatches.Count);

        var doSomething = report.HarmonyPatches.Single(patch => patch.PatchMethod == "AfterDoSomething");
        Assert.Equal(HarmonyPatchKind.Postfix, doSomething.Kind);
        Assert.Equal("TestModFixture.GameStub", doSomething.TargetType);
        Assert.Equal("DoSomething", doSomething.TargetMethod);

        var beforeOther = report.HarmonyPatches.Single(patch => patch.PatchMethod == "BeforeOther");
        Assert.Equal(HarmonyPatchKind.Prefix, beforeOther.Kind);
        Assert.Equal("TestModFixture.GameStub", beforeOther.TargetType);
        Assert.Equal("Other", beforeOther.TargetMethod);
        Assert.Equal(new[] { "System.Int32" }, beforeOther.ArgumentTypes);

        var transpile = report.HarmonyPatches.Single(patch => patch.PatchMethod == "TranspileOther");
        Assert.Equal(HarmonyPatchKind.Transpiler, transpile.Kind);
        Assert.Equal("TestModFixture.GameStub", transpile.TargetType);
        Assert.Equal("Other", transpile.TargetMethod);

        var finalizer = report.HarmonyPatches.Single(patch => patch.PatchMethod == "Finalizer");
        Assert.Equal(HarmonyPatchKind.Finalizer, finalizer.Kind);
        Assert.Equal("TestModFixture.GameStub", finalizer.TargetType);
        Assert.Equal("Other", finalizer.TargetMethod);

        Assert.Equal(3, report.DynamicHarmonyCalls.Count);
        Assert.Contains(
            report.DynamicHarmonyCalls,
            call => call.MethodName == "PatchAll"
                && call.CallerType == "TestModFixture.ModEntry"
                && call.CallerMethod == "Entry");
        Assert.Contains(
            report.DynamicHarmonyCalls,
            call => call.MethodName == "Patch"
                && call.CallerType == "TestModFixture.ModEntry"
                && call.CallerMethod == "Entry");
        Assert.Contains(
            report.DynamicHarmonyCalls,
            call => call.MethodName == "UnpatchAll"
                && call.CallerType == "TestModFixture.ModEntry"
                && call.CallerMethod == "Entry");

        Assert.True(report.UsesReflectionEmit);
        Assert.True(report.UsesDynamicMethod);
        Assert.True(report.UsesTypeBuilder);
        Assert.True(report.UsesAssemblyBuilder);

        Assert.Equal(2, report.PInvokeImports.Count);
        Assert.Contains(
            report.PInvokeImports,
            import => import.ModuleName == "kernel32.dll"
                && import.EntryPoint == "Sleep"
                && import.MethodName == "NativeSleep");
        Assert.Contains(
            report.PInvokeImports,
            import => import.ModuleName == "customnative"
                && import.MethodName == "NativeCustom");

        Assert.Contains(report.UnsupportedApis, usage => usage.Api == "Process.Start");
        Assert.Contains(report.UnsupportedApis, usage => usage.Api == "Win32");
        Assert.Contains(report.UnsupportedApis, usage => usage.Api == "System.Windows.Forms");
        Assert.Contains(report.UnsupportedApis, usage => usage.Api == "Microsoft.Win32.Registry");
        Assert.Contains(report.UnsupportedApis, usage => usage.Api == "DirectX");
        Assert.Contains(report.UnsupportedApis, usage => usage.Api == "Steamworks");

        var processStart = report.UnsupportedApis.Single(usage => usage.Api == "Process.Start");
        Assert.Equal("TestModFixture.ModEntry", processStart.UsedByType);
        Assert.Equal("ExerciseUnsupportedApis", processStart.UsedByMethod);

        Assert.True(report.UsesContentPatcher);
        Assert.True(report.UsesSpaceCore);
        Assert.True(report.UsesPyTK);

        Assert.True(report.UsesAsync);
        Assert.True(report.UsesThreads);
        Assert.True(report.UsesFileIo);
        Assert.True(report.UsesSocket);
        Assert.True(report.UsesHttp);

        Assert.Equal(CompatibilityLevel.Red, report.CompatibilityLevel);
        Assert.Contains(report.Issues, issue => issue.Code == "DYNAMIC_CODE" && issue.Severity == IssueSeverity.Error);
        Assert.Contains(report.Issues, issue => issue.Code == "DYNAMIC_HARMONY_CALL" && issue.Severity == IssueSeverity.Warning);
        Assert.Contains(report.Issues, issue => issue.Code == "UNSUPPORTED_PROCESS_START" && issue.Severity == IssueSeverity.Info);
        Assert.Contains(report.Issues, issue => issue.Code == "UNSUPPORTED_WIN32" && issue.Severity == IssueSeverity.Error);
        Assert.Contains(report.Issues, issue => issue.Code == "PINVOKE_IMPORT" && issue.Severity == IssueSeverity.Warning);
        Assert.Contains(report.Issues, issue => issue.Code == "USES_CONTENT_PATCHER" && issue.Severity == IssueSeverity.Warning);
        Assert.Contains(report.Issues, issue => issue.Code == "INFO_ASYNC" && issue.Severity == IssueSeverity.Info);
        Assert.Contains(report.Issues, issue => issue.Code == "INFO_FILE_IO" && issue.Severity == IssueSeverity.Info);
        Assert.DoesNotContain(report.Issues, issue => issue.Code == "NOT_SMAPI_MOD");
    }

    [Fact]
    public void Analyze_CleanModFixture_IsGreenWithAttributePatch()
    {
        var report = new ModAnalyzer().Analyze(CleanFixturePath);

        Assert.Equal("CleanModFixture", report.AssemblyName);
        Assert.True(report.IsSmapiMod);
        Assert.True(report.ReferencesSmapi);
        Assert.Contains("StardewModdingAPI", report.ReferencedAssemblies);
        Assert.Contains("0Harmony", report.ReferencedAssemblies);

        var modType = Assert.Single(report.ModTypes);
        Assert.Equal("CleanModFixture.CleanModEntry", modType.FullName);
        Assert.Equal("SwitchSMAPI.Framework.Mod", modType.BaseType);
        Assert.True(modType.IsPublic);
        Assert.False(modType.HasStaticConstructor);
        Assert.True(modType.HasEntryMethod);
        Assert.True(report.HasEntryMethod);
        Assert.Equal("CleanModFixture.CleanModEntry", report.EntryType);

        var patch = Assert.Single(report.HarmonyPatches);
        Assert.Equal("CleanModFixture.CleanPatch", patch.PatchType);
        Assert.Equal("Prefix", patch.PatchMethod);
        Assert.Equal(HarmonyPatchKind.Prefix, patch.Kind);
        Assert.Equal("CleanModFixture.GameStub", patch.TargetType);
        Assert.Equal("Update", patch.TargetMethod);

        Assert.Empty(report.DynamicHarmonyCalls);
        Assert.Empty(report.PInvokeImports);
        Assert.Empty(report.UnsupportedApis);
        Assert.False(report.UsesReflectionEmit);
        Assert.False(report.UsesContentPatcher);
        Assert.False(report.UsesSpaceCore);
        Assert.False(report.UsesPyTK);
        Assert.Equal(CompatibilityLevel.Green, report.CompatibilityLevel);
        Assert.Empty(report.Issues);
    }

    [Fact]
    public void Analyze_NonSmapiAssembly_ReturnsUnknownAndNotModIssue()
    {
        var fixtureStubsPath = Path.Combine(Path.GetDirectoryName(RichFixturePath)!, "FixtureStubs.dll");
        Assert.True(File.Exists(fixtureStubsPath));

        var report = new ModAnalyzer().Analyze(fixtureStubsPath);

        Assert.Equal("FixtureStubs", report.AssemblyName);
        Assert.False(report.IsSmapiMod);
        Assert.False(report.ReferencesSmapi);
        Assert.Empty(report.ModTypes);
        Assert.False(report.HasEntryMethod);
        Assert.Equal(CompatibilityLevel.Unknown, report.CompatibilityLevel);
        var issue = Assert.Single(report.Issues);
        Assert.Equal("NOT_SMAPI_MOD", issue.Code);
        Assert.Equal(IssueSeverity.Warning, issue.Severity);
    }

    [Fact]
    public void Analyze_MalformedDll_ReturnsErrorReportInsteadOfThrowing()
    {
        using var temporary = new TemporaryDirectory();
        var brokenPath = Path.Combine(temporary.Path, "broken.dll");
        File.WriteAllBytes(brokenPath, [0x4D, 0x5A, 0x90, 0x00, 0x03, 0x00, 0x00, 0x00]);

        var report = new ModAnalyzer().Analyze(brokenPath);

        Assert.Equal(Path.GetFullPath(brokenPath), report.AssemblyPath);
        Assert.Equal("broken", report.AssemblyName);
        Assert.Equal(CompatibilityLevel.Unknown, report.CompatibilityLevel);
        Assert.Empty(report.ModTypes);
        Assert.Empty(report.HarmonyPatches);
        Assert.Empty(report.ReferencedAssemblies);
        var issue = Assert.Single(report.Issues);
        Assert.Equal("ANALYSIS_FAILED", issue.Code);
        Assert.Equal(IssueSeverity.Error, issue.Severity);
    }

    [Fact]
    public void Analyze_MissingFile_ReturnsFileNotFoundReport()
    {
        using var temporary = new TemporaryDirectory();
        var missingPath = Path.Combine(temporary.Path, "does-not-exist.dll");

        var report = new ModAnalyzer().Analyze(missingPath);

        Assert.Equal(Path.GetFullPath(missingPath), report.AssemblyPath);
        Assert.Equal("does-not-exist", report.AssemblyName);
        Assert.Equal(CompatibilityLevel.Unknown, report.CompatibilityLevel);
        var issue = Assert.Single(report.Issues);
        Assert.Equal("FILE_NOT_FOUND", issue.Code);
        Assert.Equal(IssueSeverity.Error, issue.Severity);
    }

    [Fact]
    public void Analyze_PreCancelledToken_ThrowsOperationCanceledException()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        Assert.ThrowsAny<OperationCanceledException>(
            () => new ModAnalyzer().Analyze(CleanFixturePath, cancellationToken: cancellation.Token));
    }

    [Fact]
    public void Analyze_WithoutInformationalIssues_OmitsInfoFindings()
    {
        var report = new ModAnalyzer().Analyze(
            RichFixturePath,
            new AnalyzerOptions { IncludeInformationalIssues = false });

        Assert.DoesNotContain(report.Issues, issue => issue.Severity == IssueSeverity.Info);
        Assert.Contains(report.Issues, issue => issue.Severity == IssueSeverity.Error);
        Assert.Equal(CompatibilityLevel.Red, report.CompatibilityLevel);
        Assert.True(report.UsesAsync);
    }
}
