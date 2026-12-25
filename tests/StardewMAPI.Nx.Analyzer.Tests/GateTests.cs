using System.Text.Json;
using StardewMAPI.Nx.Analyzer.Models;
using Xunit;

namespace StardewMAPI.Nx.Analyzer.Tests;

public sealed class GateTests
{
    [Fact]
    public void Analyze_GateWarnFixture_ReportsWarningsInfoAndValidHarmony()
    {
        var report = new ModAnalyzer().Analyze(TestSupport.WarnFixturePath);

        Assert.Equal(CompatibilityLevel.Amber, report.CompatibilityLevel);
        Assert.Equal(GateVerdict.Warn, report.Verdict);
        Assert.Equal(ModKind.SmapiCodeMod, report.Kind);
        Assert.Equal(BakeDecision.BakeableWithWarnings, report.BakeDecision);
        Assert.NotNull(report.Folder);
        Assert.True(report.Folder.FileCount > 0);

        var codes = report.Issues.Select(issue => issue.Code).ToHashSet(StringComparer.Ordinal);
        Assert.Contains("REFLECTION_CREATE_DELEGATE", codes);
        Assert.Contains("REFLECTION_MAKE_GENERIC", codes);
        Assert.Contains("INFO_EXPRESSION_COMPILE", codes);
        Assert.Contains("API_PROXY_REQUEST", codes);
        Assert.DoesNotContain(report.Issues, issue => issue.Code.StartsWith("HARMONY_", StringComparison.Ordinal));
        Assert.DoesNotContain("MISSING_ASSEMBLY_DEPENDENCY", codes);
        Assert.DoesNotContain("TARGET_FRAMEWORK_LEGACY", codes);

        Assert.All(report.Issues, issue =>
        {
            Assert.False(string.IsNullOrWhiteSpace(issue.Gate));
            Assert.False(string.IsNullOrWhiteSpace(issue.Recommendation));
            Assert.Contains(issue.Gate, AnalysisGates.All);
        });

        Assert.Equal(6, report.HarmonyPatches.Count);
        Assert.Equal(3, report.CountHarmonyPatches(HarmonyPatchKind.Prefix));
        Assert.Equal(2, report.CountHarmonyPatches(HarmonyPatchKind.Postfix));
        Assert.Equal(1, report.CountHarmonyPatches(HarmonyPatchKind.Finalizer));
        Assert.All(report.HarmonyPatches.Where(patch => patch.PatchType != "GateWarnFixture.WarnConventionPatch"), patch =>
        {
            Assert.True(patch.IsStatic);
            Assert.True(patch.HasRoleAttribute);
            Assert.False(patch.IsGeneric);
        });
        var conventionPatches = report.HarmonyPatches.Where(patch => patch.PatchType == "GateWarnFixture.WarnConventionPatch").ToList();
        Assert.Equal(2, conventionPatches.Count);
        Assert.All(conventionPatches, patch => Assert.False(patch.HasRoleAttribute));
        Assert.Contains(conventionPatches, patch => patch.Kind == HarmonyPatchKind.Prefix && patch.PatchMethod == "Prefix");
        Assert.Contains(conventionPatches, patch => patch.Kind == HarmonyPatchKind.Postfix && patch.PatchMethod == "Postfix" && patch.ReturnType == "System.Int32");

        var boolPrefix = report.HarmonyPatches.Single(patch => patch.PatchType == "GateWarnFixture.WarnPatch" && patch.PatchMethod == "Prefix");
        Assert.Equal("System.Boolean", boolPrefix.ReturnType);
        Assert.Equal("GateWarnFixture.GameStub", boolPrefix.TargetType);
        Assert.Equal("Update", boolPrefix.TargetMethod);
        var specialArgs = report.HarmonyPatches.Single(patch => patch.PatchMethod == "PrefixWithSupportedArgs");
        Assert.Contains("__instance", specialArgs.ParameterNames);
        Assert.Contains("__result", specialArgs.ParameterNames);
        Assert.Contains("__state", specialArgs.ParameterNames);
        Assert.Contains("__0", specialArgs.ParameterNames);
        Assert.Contains("___field", specialArgs.ParameterNames);
        var finalizer = report.HarmonyPatches.Single(patch => patch.Kind == HarmonyPatchKind.Finalizer);
        Assert.Equal("System.Exception", finalizer.ReturnType);
        Assert.Contains("__exception", finalizer.ParameterNames);

        var request = Assert.Single(report.ApiProxyRequests);
        Assert.Equal("GateWarnFixture.IGateLocalApi", request.Interface);
        Assert.Equal("Some.TargetMod", request.TargetUniqueId);
        Assert.Equal("GateWarnFixture.ModEntry", request.CallerType);
        Assert.Equal("Entry", request.CallerMethod);
        Assert.Equal("GateWarnFixture", request.InterfaceAssembly);
        Assert.True(request.Resolved);
        Assert.True(request.IsInterface);
        Assert.True(request.IsPublic);
        Assert.True(request.ProxySupported);

        var gates = report.Gates.ToDictionary(gate => gate.Gate, StringComparer.Ordinal);
        Assert.Equal(GateVerdict.Warn, gates[AnalysisGates.DynamicCode].Verdict);
        Assert.Contains("REFLECTION_CREATE_DELEGATE", gates[AnalysisGates.DynamicCode].Codes);
        Assert.Contains("REFLECTION_MAKE_GENERIC", gates[AnalysisGates.DynamicCode].Codes);
        Assert.Equal(GateVerdict.Pass, gates[AnalysisGates.Harmony].Verdict);
        Assert.Equal(GateVerdict.Pass, gates[AnalysisGates.ApiProxy].Verdict);
        Assert.Contains("API_PROXY_REQUEST", gates[AnalysisGates.ApiProxy].Codes);
        Assert.Equal(GateVerdict.Pass, gates[AnalysisGates.Framework].Verdict);
        Assert.Equal(GateVerdict.Pass, gates[AnalysisGates.Dependencies].Verdict);
        Assert.Equal(GateVerdict.Pass, gates[AnalysisGates.Native].Verdict);
    }

    [Fact]
    public void Analyze_GateFailFixture_FlagsUnsupportedHarmonyDynamicNativeAndProxyGates()
    {
        var report = new ModAnalyzer().Analyze(TestSupport.FailFixturePath);

        Assert.Equal(CompatibilityLevel.Red, report.CompatibilityLevel);
        Assert.Equal(GateVerdict.Fail, report.Verdict);
        Assert.Equal(ModKind.SmapiCodeMod, report.Kind);
        Assert.Equal(BakeDecision.Blocked, report.BakeDecision);

        var codes = report.Issues.Select(issue => issue.Code).ToHashSet(StringComparer.Ordinal);
        Assert.Contains("API_PROXY_INTERFACE_NOT_PUBLIC", codes);
        Assert.Contains("DYNAMIC_DLR_UNSUPPORTED", codes);
        Assert.Contains("HARMONY_INSTANCE_PATCH_UNSUPPORTED", codes);
        Assert.DoesNotContain("HARMONY_NON_ATTRIBUTE_PATCH", codes);
        Assert.Contains("HARMONY_PATCH_ARGUMENT_UNSUPPORTED", codes);
        Assert.Contains("HARMONY_PATCH_RETURN_TYPE_UNSUPPORTED", codes);
        Assert.Contains("HARMONY_REVERSE_PATCH_UNSUPPORTED", codes);
        Assert.Contains("HARMONY_TRANSPILER_UNSUPPORTED", codes);
        Assert.Contains("HARMONY_FACADE_MEMBER_UNSUPPORTED", codes);
        Assert.Contains("UNSUPPORTED_SKIASHARP", codes);
        Assert.Contains("MOD_CONTENT_NON_PNG_IMAGE_UNSUPPORTED", codes);
        Assert.DoesNotContain("MOD_CONTENT_PNG_UNSUPPORTED", codes);
        Assert.DoesNotContain("MOD_CONTENT_PNG_MANAGED_DECODER", codes);
        Assert.DoesNotContain("DYNAMIC_DLR_TYPE", codes);
        Assert.DoesNotContain("API_PROXY_INTERFACE_UNRESOLVED", codes);
        Assert.DoesNotContain("MISSING_ASSEMBLY_DEPENDENCY", codes);
        Assert.DoesNotContain("HARMONY_REFERENCE_VERSION", codes);

        Assert.Equal(7, report.HarmonyPatches.Count);
        var convention = report.HarmonyPatches.Single(patch => patch.PatchMethod == "Postfix" && patch.PatchType.EndsWith("BadPatch", StringComparison.Ordinal));
        Assert.False(convention.HasRoleAttribute);
        Assert.Equal(HarmonyPatchKind.Postfix, convention.Kind);
        var instance = report.HarmonyPatches.Single(patch => patch.PatchMethod == "InstancePostfix");
        Assert.False(instance.IsStatic);
        Assert.Equal(HarmonyPatchKind.Postfix, instance.Kind);
        var transpiler = report.HarmonyPatches.Single(patch => patch.Kind == HarmonyPatchKind.Transpiler);
        Assert.Equal("Transpile", transpiler.PatchMethod);
        var reverse = report.HarmonyPatches.Single(patch => patch.Kind == HarmonyPatchKind.ReversePatch);
        Assert.Equal("Reverse", reverse.PatchMethod);
        Assert.Contains(report.HarmonyPatches, patch => patch.PatchMethod == "OkPrefix" && patch.IsStatic);

        Assert.Equal(2, report.ApiProxyRequests.Count);
        var hidden = report.ApiProxyRequests.Single(request => request.Interface == "GateFailFixture.IHiddenApi");
        Assert.True(hidden.Resolved);
        Assert.False(hidden.IsPublic);
        Assert.False(hidden.ProxySupported);
        var external = report.ApiProxyRequests.Single(request => request.Interface == "GateContracts.IExternalGateApi");
        Assert.True(external.Resolved);
        Assert.True(external.IsPublic);
        Assert.Equal("GateContracts", external.InterfaceAssembly);
        Assert.Equal("Gate.ContractsMod", external.TargetUniqueId);

        var pInvoke = Assert.Single(report.PInvokeImports);
        Assert.Equal("libSkiaSharp", pInvoke.ModuleName);
        var skia = report.UnsupportedApis.Single(usage => usage.Api == "SkiaSharp");
        Assert.True(skia.IsNativeImport);
        Assert.Equal(IssueSeverity.Error, skia.Severity);

        var jpgIssue = Assert.Single(report.Issues, issue =>
            issue.Code == "MOD_CONTENT_NON_PNG_IMAGE_UNSUPPORTED" && issue.Message.Contains("assets/photo.jpg", StringComparison.Ordinal));
        Assert.Equal(IssueSeverity.Error, jpgIssue.Severity);
        Assert.Equal(AnalysisGates.Content, jpgIssue.Gate);
        var webpIssue = Assert.Single(report.Issues, issue =>
            issue.Code == "MOD_CONTENT_NON_PNG_IMAGE_UNSUPPORTED" && issue.Message.Contains("assets/anim.webp", StringComparison.Ordinal));
        Assert.Equal(IssueSeverity.Error, webpIssue.Severity);
        Assert.Equal(AnalysisGates.Content, webpIssue.Gate);

        var gates = report.Gates.ToDictionary(gate => gate.Gate, StringComparer.Ordinal);
        Assert.Equal(GateVerdict.Fail, gates[AnalysisGates.Harmony].Verdict);
        Assert.Equal(GateVerdict.Fail, gates[AnalysisGates.DynamicCode].Verdict);
        Assert.Equal(GateVerdict.Fail, gates[AnalysisGates.ApiProxy].Verdict);
        Assert.Equal(GateVerdict.Fail, gates[AnalysisGates.Native].Verdict);
        Assert.Equal(GateVerdict.Fail, gates[AnalysisGates.Content].Verdict);
        Assert.Contains("MOD_CONTENT_NON_PNG_IMAGE_UNSUPPORTED", gates[AnalysisGates.Content].Codes);
        Assert.Equal(GateVerdict.Pass, gates[AnalysisGates.Dependencies].Verdict);
        Assert.Equal(GateVerdict.Pass, gates[AnalysisGates.Framework].Verdict);
    }

    [Fact]
    public void Analyze_GateFailFixtureWithoutContracts_FlagsUnresolvedProxyAndMissingDependency()
    {
        using var temporary = new TemporaryDirectory();
        var directory = Path.Combine(temporary.Path, "FailMod");
        var dllPath = TestSupport.CopyDllToDirectory(directory, TestSupport.FailFixturePath);

        var report = new ModAnalyzer().Analyze(dllPath);

        Assert.Equal(CompatibilityLevel.Red, report.CompatibilityLevel);
        Assert.Contains(report.Issues, issue => issue.Code == "API_PROXY_INTERFACE_UNRESOLVED" && issue.Severity == IssueSeverity.Error);
        Assert.Contains(report.Issues, issue => issue.Code == "MISSING_ASSEMBLY_DEPENDENCY" && issue.Severity == IssueSeverity.Warning
            && issue.Message.Contains("GateContracts", StringComparison.Ordinal));
        Assert.Contains(report.Issues, issue => issue.Code == "API_PROXY_INTERFACE_NOT_PUBLIC" && issue.Severity == IssueSeverity.Error);

        var unresolved = report.ApiProxyRequests.Single(request => request.Interface == "GateContracts.IExternalGateApi");
        Assert.False(unresolved.Resolved);
        Assert.False(unresolved.ProxySupported);

        var gates = report.Gates.ToDictionary(gate => gate.Gate, StringComparer.Ordinal);
        Assert.Equal(GateVerdict.Fail, gates[AnalysisGates.ApiProxy].Verdict);
        Assert.Equal(GateVerdict.Warn, gates[AnalysisGates.Dependencies].Verdict);
    }

    [Fact]
    public void Analyze_RichFixture_ClassifiesDynamicHarmonyCallsAndTranspiler()
    {
        var report = new ModAnalyzer().Analyze(TestSupport.RichFixturePath);

        Assert.Equal(CompatibilityLevel.Red, report.CompatibilityLevel);
        Assert.Contains(report.Issues, issue =>
            issue.Code == "HARMONY_TRANSPILER_UNSUPPORTED"
            && issue.Severity == IssueSeverity.Info
            && issue.Gate == AnalysisGates.Harmony);
        Assert.DoesNotContain(report.Issues, issue => issue.Code == "HARMONY_NON_ATTRIBUTE_PATCH");
        Assert.DoesNotContain(report.Issues, issue => issue.Code == "HARMONY_INSTANCE_PATCH_UNSUPPORTED");
        Assert.DoesNotContain(report.Issues, issue => issue.Code == "HARMONY_PATCH_RETURN_TYPE_UNSUPPORTED");

        var dynamicIssues = report.Issues
            .Where(issue => issue.Code == "DYNAMIC_HARMONY_CALL")
            .ToList();
        Assert.Equal(3, dynamicIssues.Count);
        Assert.Contains(dynamicIssues, issue => issue.Severity == IssueSeverity.Warning && issue.Message.Contains("HarmonyLib.Harmony.Patch'", StringComparison.Ordinal));
        Assert.Contains(dynamicIssues, issue => issue.Severity == IssueSeverity.Warning && issue.Message.Contains("UnpatchAll", StringComparison.Ordinal));
        Assert.Contains(dynamicIssues, issue => issue.Severity == IssueSeverity.Info && issue.Message.Contains("PatchAll", StringComparison.Ordinal));

        var finalizer = report.HarmonyPatches.Single(patch => patch.Kind == HarmonyPatchKind.Finalizer);
        Assert.True(finalizer.IsStatic);
        Assert.True(finalizer.HasRoleAttribute);

        var gates = report.Gates.ToDictionary(gate => gate.Gate, StringComparer.Ordinal);
        Assert.Equal(GateVerdict.Warn, gates[AnalysisGates.Harmony].Verdict);
        Assert.Equal(GateVerdict.Fail, gates[AnalysisGates.DynamicCode].Verdict);
        Assert.Equal(GateVerdict.Fail, gates[AnalysisGates.UnsupportedApi].Verdict);

        var withoutInfo = new ModAnalyzer().Analyze(
            TestSupport.RichFixturePath,
            new AnalyzerOptions { IncludeInformationalIssues = false });
        Assert.DoesNotContain(withoutInfo.Issues, issue => issue.Severity == IssueSeverity.Info);
        Assert.DoesNotContain(withoutInfo.Issues, issue => issue.Code == "API_PROXY_REQUEST");
        Assert.Equal(3, withoutInfo.DynamicHarmonyCalls.Count);
    }

    [Fact]
    public void Analyze_CleanFixture_AllGatesPassAndBakeable()
    {
        var report = new ModAnalyzer().Analyze(TestSupport.CleanFixturePath);

        Assert.Equal(CompatibilityLevel.Green, report.CompatibilityLevel);
        Assert.Equal(GateVerdict.Pass, report.Verdict);
        Assert.Equal(ModKind.SmapiCodeMod, report.Kind);
        Assert.Equal(BakeDecision.Bakeable, report.BakeDecision);
        Assert.Empty(report.Issues);
        Assert.All(report.Gates, gate => Assert.Equal(GateVerdict.Pass, gate.Verdict));
        Assert.NotNull(report.Folder);
        Assert.True(report.Folder.FileCount > 0);
        Assert.Equal("System.Void", Assert.Single(report.HarmonyPatches).ReturnType);
    }

    [Fact]
    public void AnalyzeManifest_ClassifiesContentPackAssetOnlyAndUnsupportedFramework()
    {
        using var temporary = new TemporaryDirectory();
        var analyzer = new ModAnalyzer();

        var packDirectory = Path.Combine(temporary.Path, "FrameworkPack");
        var packManifest = TestSupport.WriteManifest(
            packDirectory,
            """
            {
              "Name": "Example Pack",
              "Author": "Tester",
              "Version": "1.2.0",
              "UniqueID": "Tester.ExamplePack",
              "ContentPackFor": { "UniqueID": "Test.Framework", "MinimumVersion": "2.0.0" }
            }
            """);
        File.WriteAllText(Path.Combine(packDirectory, "content.json"), "[]");
        Directory.CreateDirectory(Path.Combine(packDirectory, "i18n"));
        File.WriteAllText(Path.Combine(packDirectory, "i18n", "default.json"), "{}");

        var pack = analyzer.AnalyzeManifest(packManifest);
        Assert.Equal(ModKind.ContentPack, pack.Kind);
        Assert.Equal(CompatibilityLevel.Green, pack.CompatibilityLevel);
        Assert.Equal(GateVerdict.Pass, pack.Verdict);
        Assert.Equal(BakeDecision.ContentPack, pack.BakeDecision);
        Assert.False(pack.IsSmapiMod);
        Assert.Null(pack.ManifestEntryDllMatches);
        Assert.NotNull(pack.Manifest);
        Assert.Equal("Test.Framework", pack.Manifest.ContentPackFor);
        Assert.Equal("2.0.0", pack.Manifest.ContentPackForMinimumVersion);
        Assert.NotNull(pack.Folder);
        Assert.True(pack.Folder.HasContentJson);
        Assert.Contains(pack.Issues, issue => issue.Code == "CONTENT_PACK_REQUIRES_FRAMEWORK" && issue.Severity == IssueSeverity.Info && issue.Gate == AnalysisGates.Content);
        Assert.Equal(GateVerdict.Pass, pack.Gates.Single(gate => gate.Gate == AnalysisGates.Content).Verdict);

        var cpDirectory = Path.Combine(temporary.Path, "ContentPatcherPack");
        var cpManifest = TestSupport.WriteManifest(
            cpDirectory,
            """
            {
              "Name": "CP Pack",
              "Author": "Tester",
              "Version": "1.0.0",
              "UniqueID": "Tester.CPPack",
              "ContentPackFor": { "UniqueID": "Pathoschild.ContentPatcher" }
            }
            """);
        var cpPack = analyzer.AnalyzeManifest(cpManifest);
        Assert.Equal(ModKind.ContentPack, cpPack.Kind);
        Assert.Equal(CompatibilityLevel.Green, cpPack.CompatibilityLevel);
        Assert.Equal(GateVerdict.Pass, cpPack.Verdict);
        Assert.Equal(BakeDecision.ContentPack, cpPack.BakeDecision);
        Assert.Contains(cpPack.Issues, issue => issue.Code == "CONTENT_PACK_REQUIRES_FRAMEWORK" && issue.Severity == IssueSeverity.Info && issue.Gate == AnalysisGates.Content);
        Assert.DoesNotContain(cpPack.Issues, issue => issue.Code == "CONTENT_PACK_FRAMEWORK_UNSUPPORTED");
        Assert.Equal(GateVerdict.Pass, cpPack.Gates.Single(gate => gate.Gate == AnalysisGates.Content).Verdict);

        var assetDirectory = Path.Combine(temporary.Path, "AssetOnly");
        var assetManifest = TestSupport.WriteManifest(
            assetDirectory,
            """
            {
              "Name": "Assets Only",
              "Author": "Tester",
              "Version": "0.1.0",
              "UniqueID": "Tester.AssetsOnly"
            }
            """);
        var asset = analyzer.AnalyzeManifest(assetManifest);
        Assert.Equal(ModKind.AssetOnly, asset.Kind);
        Assert.Equal(CompatibilityLevel.Amber, asset.CompatibilityLevel);
        Assert.Equal(GateVerdict.Warn, asset.Verdict);
        Assert.Equal(BakeDecision.NoCode, asset.BakeDecision);
        Assert.Contains(asset.Issues, issue => issue.Code == "ASSET_ONLY_MOD" && issue.Severity == IssueSeverity.Warning && issue.Gate == AnalysisGates.Content);
    }

    [Fact]
    public void AnalyzeManifest_EntryDllAndManifestErrors_AreBlocked()
    {
        using var temporary = new TemporaryDirectory();
        var analyzer = new ModAnalyzer();

        var missingDirectory = Path.Combine(temporary.Path, "MissingEntry");
        var missingManifest = TestSupport.WriteManifest(
            missingDirectory,
            """
            {
              "Name": "Missing Entry",
              "Author": "Tester",
              "Version": "1.0.0",
              "UniqueID": "Tester.MissingEntry",
              "EntryDll": "Missing.dll"
            }
            """);
        var missing = analyzer.AnalyzeManifest(missingManifest);
        Assert.Equal(ModKind.SmapiCodeMod, missing.Kind);
        Assert.Equal(CompatibilityLevel.Red, missing.CompatibilityLevel);
        Assert.Equal(GateVerdict.Fail, missing.Verdict);
        Assert.Equal(BakeDecision.Blocked, missing.BakeDecision);
        Assert.Equal("Missing", missing.AssemblyName);
        Assert.Contains(missing.Issues, issue => issue.Code == "ENTRY_DLL_NOT_FOUND" && issue.Severity == IssueSeverity.Error && issue.Gate == AnalysisGates.ModEntry);

        var outsideDirectory = Path.Combine(temporary.Path, "OutsideEntry");
        var outsideManifest = TestSupport.WriteManifest(
            outsideDirectory,
            """
            {
              "Name": "Outside Entry",
              "Author": "Tester",
              "Version": "1.0.0",
              "UniqueID": "Tester.OutsideEntry",
              "EntryDll": "..\\Escape.dll"
            }
            """);
        var outside = analyzer.AnalyzeManifest(outsideManifest);
        Assert.Equal(CompatibilityLevel.Red, outside.CompatibilityLevel);
        Assert.Contains(outside.Issues, issue => issue.Code == "ENTRY_DLL_OUTSIDE_MOD" && issue.Severity == IssueSeverity.Error);

        var invalidDirectory = Path.Combine(temporary.Path, "InvalidManifest");
        var invalidManifest = TestSupport.WriteManifest(invalidDirectory, "{ not json");
        var invalid = analyzer.AnalyzeManifest(invalidManifest);
        Assert.Equal(ModKind.Unknown, invalid.Kind);
        Assert.Equal(CompatibilityLevel.Red, invalid.CompatibilityLevel);
        Assert.Equal(GateVerdict.Fail, invalid.Verdict);
        Assert.Contains(invalid.Issues, issue => issue.Code == "MANIFEST_INVALID" && issue.Severity == IssueSeverity.Error && issue.Gate == AnalysisGates.Manifest);

        var missingFile = analyzer.AnalyzeManifest(Path.Combine(temporary.Path, "nope", "manifest.json"));
        Assert.Equal(CompatibilityLevel.Unknown, missingFile.CompatibilityLevel);
        Assert.Equal(GateVerdict.Unknown, missingFile.Verdict);
        Assert.Contains(missingFile.Issues, issue => issue.Code == "FILE_NOT_FOUND" && issue.Gate == AnalysisGates.Input);
    }

    [Theory]
    [InlineData("..\\Escape.dll")]
    [InlineData("../Escape.dll")]
    [InlineData("..\\sub\\..\\Escape.dll")]
    [InlineData("/tmp/Escape.dll")]
    [InlineData("C:\\Escape.dll")]
    [InlineData("\\\\server\\share\\Escape.dll")]
    public void AnalyzeManifest_EntryDllTraversalOrAbsolutePath_IsOutsideModOnAllPlatforms(string entryDll)
    {
        using var temporary = new TemporaryDirectory();
        var directory = Path.Combine(temporary.Path, "OutsideEntry");
        var manifestPath = TestSupport.WriteManifest(
            directory,
            JsonSerializer.Serialize(new
            {
                Name = "Outside Entry",
                Author = "Tester",
                Version = "1.0.0",
                UniqueID = "Tester.OutsideEntry",
                EntryDll = entryDll,
            }));

        var report = new ModAnalyzer().AnalyzeManifest(manifestPath);

        Assert.Equal(ModKind.SmapiCodeMod, report.Kind);
        Assert.Equal(CompatibilityLevel.Red, report.CompatibilityLevel);
        Assert.Equal(GateVerdict.Fail, report.Verdict);
        Assert.Equal(BakeDecision.Blocked, report.BakeDecision);
        var issue = Assert.Single(report.Issues);
        Assert.Equal("ENTRY_DLL_OUTSIDE_MOD", issue.Code);
        Assert.Equal(IssueSeverity.Error, issue.Severity);
        Assert.Equal(AnalysisGates.ModEntry, issue.Gate);
        Assert.Contains(entryDll, issue.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(report.Issues, candidate => candidate.Code is "ENTRY_DLL_NOT_FOUND" or "ENTRY_DLL_INVALID_PATH");
    }

    [Fact]
    public void AnalyzeManifest_EntryDllWithBackslashSubdirectory_IsNormalizedOnAllPlatforms()
    {
        using var temporary = new TemporaryDirectory();
        var directory = Path.Combine(temporary.Path, "NestedEntry");
        TestSupport.CopyDllToDirectory(Path.Combine(directory, "bin"), TestSupport.CleanFixturePath);
        var manifestPath = TestSupport.WriteManifest(
            directory,
            """
            {
              "Name": "Nested Entry",
              "Author": "Tester",
              "Version": "1.0.0",
              "UniqueID": "Tester.NestedEntry",
              "EntryDll": "bin\\CleanModFixture.dll"
            }
            """);

        var report = new ModAnalyzer().AnalyzeManifest(manifestPath);

        Assert.Equal("CleanModFixture", report.AssemblyName);
        Assert.Equal(CompatibilityLevel.Green, report.CompatibilityLevel);
        Assert.Equal(GateVerdict.Pass, report.Verdict);
        Assert.True(report.ManifestEntryDllMatches);
        Assert.Empty(report.Issues);
    }

    [Fact]
    public void AnalyzeManifest_CleanModWithSmapiVersionCheck_FlagsTooNewMinimumApiVersion()
    {
        using var temporary = new TemporaryDirectory();
        var directory = Path.Combine(temporary.Path, "CleanMod");
        TestSupport.CopyDllToDirectory(directory, TestSupport.CleanFixturePath);
        var manifestPath = TestSupport.WriteManifest(
            directory,
            """
            {
              "Name": "Clean Mod",
              "Author": "Tester",
              "Version": "1.0.0",
              "UniqueID": "Tester.Clean",
              "EntryDll": "CleanModFixture.dll",
              "MinimumApiVersion": "9.0.0"
            }
            """);

        var report = new ModAnalyzer().AnalyzeManifest(manifestPath);
        Assert.Equal("CleanModFixture", report.AssemblyName);
        Assert.NotNull(report.Manifest);
        Assert.True(report.ManifestEntryDllMatches);
        Assert.Equal(CompatibilityLevel.Red, report.CompatibilityLevel);
        Assert.Equal(BakeDecision.Blocked, report.BakeDecision);
        Assert.Contains(report.Issues, issue => issue.Code == "SMAPI_VERSION_UNSUPPORTED" && issue.Severity == IssueSeverity.Error && issue.Gate == AnalysisGates.Framework);
        Assert.Equal(GateVerdict.Fail, report.Gates.Single(gate => gate.Gate == AnalysisGates.Framework).Verdict);

        File.WriteAllText(
            manifestPath,
            """
            {
              "Name": "Clean Mod",
              "Author": "Tester",
              "Version": "1.0.0",
              "UniqueID": "Tester.Clean",
              "EntryDll": "CleanModFixture.dll",
              "MinimumApiVersion": "4.5.2"
            }
            """);
        var supported = new ModAnalyzer().AnalyzeManifest(manifestPath);
        Assert.Equal(CompatibilityLevel.Green, supported.CompatibilityLevel);
        Assert.Equal(BakeDecision.Bakeable, supported.BakeDecision);
    }

    [Fact]
    public void Analyze_ManifestUnsupportedDependencies_AreInfoOnlyAndKeepGreen()
    {
        using var temporary = new TemporaryDirectory();
        var directory = Path.Combine(temporary.Path, "CleanMod");
        TestSupport.CopyDllToDirectory(directory, TestSupport.CleanFixturePath);
        TestSupport.WriteManifest(
            directory,
            """
            {
              "Name": "Clean Mod",
              "Author": "Tester",
              "Version": "1.0.0",
              "UniqueID": "Tester.Clean",
              "EntryDll": "CleanModFixture.dll",
              "MinimumApiVersion": "4.0.0",
              "Dependencies": [ "Pathoschild.ContentPatcher", "SpaceCore" ]
            }
            """);

        var report = new ModAnalyzer().Analyze(Path.Combine(directory, "CleanModFixture.dll"));

        Assert.Equal(CompatibilityLevel.Green, report.CompatibilityLevel);
        Assert.Equal(2, report.Issues.Count(issue => issue.Code == "MANIFEST_UNSUPPORTED_DEPENDENCY" && issue.Severity == IssueSeverity.Info));
        Assert.Equal(GateVerdict.Pass, report.Gates.Single(gate => gate.Gate == AnalysisGates.Content).Verdict);
    }

    [Fact]
    public void Analyze_MutatedTargetFrameworkAndPlatform_AreGated()
    {
        using var temporary = new TemporaryDirectory();

        var net48Path = TestSupport.MutateCopy(
            temporary,
            TestSupport.CleanFixturePath,
            "net48",
            assembly => TestSupport.SetTargetFramework(assembly, ".NETFramework,Version=v4.8"));
        var net48 = new ModAnalyzer().Analyze(net48Path);
        Assert.Equal(CompatibilityLevel.Red, net48.CompatibilityLevel);
        Assert.Equal(BakeDecision.Blocked, net48.BakeDecision);
        Assert.Contains(net48.Issues, issue => issue.Code == "TARGET_FRAMEWORK_UNSUPPORTED" && issue.Severity == IssueSeverity.Error && issue.Gate == AnalysisGates.Framework);
        Assert.Equal(GateVerdict.Fail, net48.Gates.Single(gate => gate.Gate == AnalysisGates.Framework).Verdict);

        var netstandardPath = TestSupport.MutateCopy(
            temporary,
            TestSupport.CleanFixturePath,
            "netstandard20",
            assembly => TestSupport.SetTargetFramework(assembly, ".NETStandard,Version=v2.0"));
        var netstandard = new ModAnalyzer().Analyze(netstandardPath);
        Assert.Equal(CompatibilityLevel.Amber, netstandard.CompatibilityLevel);
        Assert.Equal(BakeDecision.BakeableWithWarnings, netstandard.BakeDecision);
        Assert.Contains(netstandard.Issues, issue => issue.Code == "TARGET_FRAMEWORK_LEGACY" && issue.Severity == IssueSeverity.Warning && issue.Gate == AnalysisGates.Framework);

        var windowsPath = TestSupport.MutateCopy(
            temporary,
            TestSupport.CleanFixturePath,
            "windows-tfm",
            assembly => TestSupport.AddTargetPlatform(assembly, "Windows,Version=7.0"));
        var windows = new ModAnalyzer().Analyze(windowsPath);
        Assert.Equal(CompatibilityLevel.Red, windows.CompatibilityLevel);
        Assert.Contains(windows.Issues, issue => issue.Code == "TARGET_PLATFORM_WINDOWS" && issue.Severity == IssueSeverity.Error && issue.Gate == AnalysisGates.Framework);
    }

    [Fact]
    public void Analyze_MutatedHarmonyReferenceAndMissingAssembly_AreDependencyWarnings()
    {
        using var temporary = new TemporaryDirectory();

        var harmonyPath = TestSupport.MutateCopy(
            temporary,
            TestSupport.CleanFixturePath,
            "harmony233",
            assembly => TestSupport.SetAssemblyReferenceVersion(assembly, "0Harmony", new Version(2, 3, 3, 0)));
        var harmony = new ModAnalyzer().Analyze(harmonyPath);
        Assert.Equal(CompatibilityLevel.Amber, harmony.CompatibilityLevel);
        Assert.Contains(harmony.Issues, issue => issue.Code == "HARMONY_REFERENCE_VERSION" && issue.Severity == IssueSeverity.Warning
            && issue.Gate == AnalysisGates.Dependencies && issue.Message.Contains("2.3.3", StringComparison.Ordinal));
        Assert.Equal(GateVerdict.Warn, harmony.Gates.Single(gate => gate.Gate == AnalysisGates.Dependencies).Verdict);
        Assert.Equal(GateVerdict.Pass, harmony.Gates.Single(gate => gate.Gate == AnalysisGates.Harmony).Verdict);

        var missingPath = TestSupport.MutateCopy(
            temporary,
            TestSupport.CleanFixturePath,
            "missing-ref",
            assembly => TestSupport.AddAssemblyReference(assembly, "MissingDependencyMod"));
        var missing = new ModAnalyzer().Analyze(missingPath);
        Assert.Equal(CompatibilityLevel.Amber, missing.CompatibilityLevel);
        var issue = Assert.Single(missing.Issues, candidate => candidate.Code == "MISSING_ASSEMBLY_DEPENDENCY");
        Assert.Equal(IssueSeverity.Warning, issue.Severity);
        Assert.Equal(AnalysisGates.Dependencies, issue.Gate);
        Assert.Contains("MissingDependencyMod", issue.Message, StringComparison.Ordinal);
        Assert.False(string.IsNullOrWhiteSpace(issue.Recommendation));
    }

    [Fact]
    public void Analyze_PngModFixture_IsBakeableWithManagedDecoderInfo()
    {
        using var temporary = new TemporaryDirectory();
        var dllPath = CreatePngMod(temporary, "PngMod", PngSignatureWithIhdr);
        var report = new ModAnalyzer().Analyze(dllPath);

        Assert.Equal(CompatibilityLevel.Green, report.CompatibilityLevel);
        Assert.Equal(GateVerdict.Pass, report.Verdict);
        Assert.Equal(BakeDecision.Bakeable, report.BakeDecision);
        Assert.Equal(ModKind.SmapiCodeMod, report.Kind);

        var issue = Assert.Single(report.Issues);
        Assert.Equal("MOD_CONTENT_PNG_MANAGED_DECODER", issue.Code);
        Assert.Equal(IssueSeverity.Info, issue.Severity);
        Assert.Equal(AnalysisGates.Content, issue.Gate);
        Assert.Contains("use-managed-mod-content-images", issue.Message, StringComparison.Ordinal);
        Assert.Contains("StardewMAPI.Nx.ModContent.dll", issue.Message, StringComparison.Ordinal);
        Assert.Contains("PNG signature verified in the mod folder", issue.Message, StringComparison.Ordinal);
        Assert.Contains("stage_bake.sh", issue.Recommendation ?? string.Empty, StringComparison.Ordinal);
        Assert.Contains("--mod-content-images", issue.Recommendation ?? string.Empty, StringComparison.Ordinal);
        Assert.DoesNotContain(report.Issues, candidate => candidate.Code == "MOD_CONTENT_PNG_UNSUPPORTED");

        var gates = report.Gates.ToDictionary(gate => gate.Gate, StringComparer.Ordinal);
        Assert.Equal(GateVerdict.Pass, gates[AnalysisGates.Content].Verdict);
        Assert.Contains("MOD_CONTENT_PNG_MANAGED_DECODER", gates[AnalysisGates.Content].Codes);
        Assert.Equal(GateVerdict.Pass, gates[AnalysisGates.Native].Verdict);
        Assert.Equal(GateVerdict.Pass, gates[AnalysisGates.Dependencies].Verdict);
        Assert.Equal(GateVerdict.Pass, gates[AnalysisGates.Framework].Verdict);

        // When the asset is not beside the analyzed DLL the gate still passes with an unverified note.
        var unverified = new ModAnalyzer().Analyze(TestSupport.PngFixturePath);
        Assert.Equal(CompatibilityLevel.Green, unverified.CompatibilityLevel);
        Assert.Equal(GateVerdict.Pass, unverified.Verdict);
        var unverifiedIssue = Assert.Single(unverified.Issues);
        Assert.Equal("MOD_CONTENT_PNG_MANAGED_DECODER", unverifiedIssue.Code);
        Assert.Contains("could not be verified in the mod folder", unverifiedIssue.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("JPEG", "JPEG")]
    [InlineData("WebP", "WebP")]
    [InlineData("BMP", "BMP")]
    [InlineData("GIF", "GIF")]
    [InlineData("unknown", "non-PNG")]
    public void Analyze_MislabeledPngAsset_IsBlocked(string kind, string expectedFormat)
    {
        using var temporary = new TemporaryDirectory();
        var dllPath = CreatePngMod(temporary, "PngMod-" + kind, CreateNonPngBytes(kind));

        var report = new ModAnalyzer().Analyze(dllPath);

        Assert.Equal(CompatibilityLevel.Red, report.CompatibilityLevel);
        Assert.Equal(GateVerdict.Fail, report.Verdict);
        Assert.Equal(BakeDecision.Blocked, report.BakeDecision);
        var issue = Assert.Single(report.Issues);
        Assert.Equal("MOD_CONTENT_NON_PNG_IMAGE_UNSUPPORTED", issue.Code);
        Assert.Equal(IssueSeverity.Error, issue.Severity);
        Assert.Equal(AnalysisGates.Content, issue.Gate);
        Assert.Contains("assets/buildings.png", issue.Message, StringComparison.Ordinal);
        Assert.Contains($"contains {expectedFormat} data", issue.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(report.Issues, candidate => candidate.Code == "MOD_CONTENT_PNG_MANAGED_DECODER");

        var gates = report.Gates.ToDictionary(gate => gate.Gate, StringComparer.Ordinal);
        Assert.Equal(GateVerdict.Fail, gates[AnalysisGates.Content].Verdict);
        Assert.Equal(GateVerdict.Pass, gates[AnalysisGates.Native].Verdict);
    }

    [Fact]
    public void Analyze_LargeFiles_AddAssetGateWarnings()
    {
        using var temporary = new TemporaryDirectory();
        var directory = Path.Combine(temporary.Path, "BigMod");
        TestSupport.CopyDllToDirectory(directory, TestSupport.CleanFixturePath);
        TestSupport.WriteManifest(
            directory,
            """
            {
              "Name": "Big Mod",
              "Author": "Tester",
              "Version": "1.0.0",
              "UniqueID": "Tester.Big",
              "EntryDll": "CleanModFixture.dll"
            }
            """);
        var assetsDirectory = Path.Combine(directory, "assets");
        Directory.CreateDirectory(assetsDirectory);
        var bigFile = Path.Combine(assetsDirectory, "big.bin");
        using (var stream = new FileStream(bigFile, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            stream.SetLength(64L * 1024 * 1024 + 1);
        }

        var report = new ModAnalyzer().Analyze(Path.Combine(directory, "CleanModFixture.dll"));
        var issue = Assert.Single(report.Issues, candidate => candidate.Code == "LARGE_MOD_FILE");
        Assert.Equal(IssueSeverity.Warning, issue.Severity);
        Assert.Equal(AnalysisGates.Assets, issue.Gate);
        Assert.NotNull(report.Folder);
        Assert.Equal("assets/big.bin", report.Folder.LargestFile);
        Assert.Equal(64L * 1024 * 1024 + 1, report.Folder.LargestFileBytes);
        Assert.Equal(CompatibilityLevel.Amber, report.CompatibilityLevel);
        Assert.Equal(BakeDecision.BakeableWithWarnings, report.BakeDecision);
        Assert.DoesNotContain(report.Issues, candidate => candidate.Code == "LARGE_MOD_DATA");

        for (var index = 0; index < 4; index++)
        {
            var path = Path.Combine(assetsDirectory, $"part{index}.bin");
            using var stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);
            stream.SetLength(60L * 1024 * 1024);
        }

        var totalReport = new ModAnalyzer().Analyze(Path.Combine(directory, "CleanModFixture.dll"));
        var totalIssue = Assert.Single(totalReport.Issues, candidate => candidate.Code == "LARGE_MOD_DATA");
        Assert.Equal(IssueSeverity.Warning, totalIssue.Severity);
        Assert.Equal(AnalysisGates.Assets, totalIssue.Gate);
        Assert.NotNull(totalReport.Folder);
        Assert.True(totalReport.Folder.TotalBytes > 256L * 1024 * 1024);
        Assert.Contains(totalReport.Issues, candidate => candidate.Code == "LARGE_MOD_FILE");
    }

    private static readonly byte[] PngSignatureWithIhdr =
    [
        0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A,
        0x00, 0x00, 0x00, 0x0D, 0x49, 0x48, 0x44, 0x52,
    ];

    private static string CreatePngMod(TemporaryDirectory temporary, string directoryName, byte[]? imageBytes)
    {
        var directory = Path.Combine(temporary.Path, directoryName);
        var dllPath = TestSupport.CopyDllToDirectory(directory, TestSupport.PngFixturePath);
        TestSupport.WriteManifest(
            directory,
            """
            {
              "Name": "PNG Mod",
              "Author": "Tester",
              "Version": "1.0.0",
              "UniqueID": "Tester.PngMod",
              "EntryDll": "PngModFixture.dll"
            }
            """);
        if (imageBytes is not null)
        {
            var assetsDirectory = Path.Combine(directory, "assets");
            Directory.CreateDirectory(assetsDirectory);
            File.WriteAllBytes(Path.Combine(assetsDirectory, "buildings.png"), imageBytes);
        }

        return dllPath;
    }

    private static byte[] CreateNonPngBytes(string kind) => kind switch
    {
        "JPEG" => [0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10, 0x4A, 0x46, 0x49, 0x46],
        "WebP" => [0x52, 0x49, 0x46, 0x46, 0x10, 0x00, 0x00, 0x00, 0x57, 0x45, 0x42, 0x50],
        "BMP" => [0x42, 0x4D, 0x36, 0x00, 0x00, 0x00, 0x00, 0x00],
        "GIF" => [0x47, 0x49, 0x46, 0x38, 0x39, 0x61, 0x01, 0x00],
        _ => [0x6E, 0x6F, 0x74, 0x20, 0x61, 0x20, 0x50, 0x4E, 0x47],
    };
}
