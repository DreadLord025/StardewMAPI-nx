using System.Text.Json;
using StardewMAPI.Nx.Analyzer.Models;
using Xunit;

namespace StardewMAPI.Nx.Analyzer.Tests;

public sealed class ManifestAndSerializationTests
{
    private static readonly string RichFixturePath = typeof(TestModFixture.ModEntry).Assembly.Location;
    private static readonly string CleanFixturePath = typeof(CleanModFixture.CleanModEntry).Assembly.Location;

    [Fact]
    public void Analyze_WithFolderManifest_ParsesManifestAndChecksEntryDll()
    {
        using var temporary = new TemporaryDirectory();
        CopyCleanFixtureTo(temporary.Path);
        var manifestPath = Path.Combine(temporary.Path, "manifest.json");
        File.WriteAllText(
            manifestPath,
            """
            {
              "Name": "Clean Test Mod",
              "Author": "Unit Tester",
              "Version": "1.2.3",
              "UniqueID": "UnitTester.CleanMod",
              "EntryDll": "CleanModFixture.dll",
              "MinimumApiVersion": "4.0.0",
              "Dependencies": [
                "ContentPatcher",
                { "UniqueID": "SpaceCore", "IsRequired": true }
              ]
            }
            """);

        var analyzer = new ModAnalyzer();
        var dllPath = Path.Combine(temporary.Path, "CleanModFixture.dll");
        var report = analyzer.Analyze(dllPath);

        Assert.Equal(CompatibilityLevel.Green, report.CompatibilityLevel);
        Assert.NotNull(report.Manifest);
        Assert.Equal(Path.GetFullPath(manifestPath), report.Manifest.ManifestPath);
        Assert.Equal("Clean Test Mod", report.Manifest.Name);
        Assert.Equal("Unit Tester", report.Manifest.Author);
        Assert.Equal("1.2.3", report.Manifest.Version);
        Assert.Equal("UnitTester.CleanMod", report.Manifest.UniqueId);
        Assert.Equal("CleanModFixture.dll", report.Manifest.EntryDll);
        Assert.Equal("4.0.0", report.Manifest.MinimumApiVersion);
        Assert.Equal(new[] { "ContentPatcher", "SpaceCore" }, report.Manifest.Dependencies);
        Assert.True(report.ManifestEntryDllMatches);
        Assert.DoesNotContain(report.Issues, issue => issue.Code == "ENTRY_DLL_MISMATCH");

        File.WriteAllText(
            manifestPath,
            """
            {
              "Name": "Clean Test Mod",
              "UniqueID": "UnitTester.CleanMod",
              "EntryDll": "OtherMod.dll"
            }
            """);

        var mismatchReport = analyzer.Analyze(dllPath);
        Assert.NotNull(mismatchReport.Manifest);
        Assert.False(mismatchReport.ManifestEntryDllMatches);
        Assert.Contains(mismatchReport.Issues, issue => issue.Code == "ENTRY_DLL_MISMATCH" && issue.Severity == IssueSeverity.Warning);
        Assert.Equal(CompatibilityLevel.Amber, mismatchReport.CompatibilityLevel);

        var noFolderReport = analyzer.Analyze(dllPath, new AnalyzerOptions { ScanModFolder = false });
        Assert.Null(noFolderReport.Manifest);
        Assert.Null(noFolderReport.ManifestEntryDllMatches);
        Assert.Equal(CompatibilityLevel.Green, noFolderReport.CompatibilityLevel);
    }

    [Fact]
    public void Analyze_WithMalformedManifest_AddsWarningButStillAnalyzesAssembly()
    {
        using var temporary = new TemporaryDirectory();
        CopyCleanFixtureTo(temporary.Path);
        File.WriteAllText(Path.Combine(temporary.Path, "manifest.json"), "{ this is not json");

        var report = new ModAnalyzer().Analyze(Path.Combine(temporary.Path, "CleanModFixture.dll"));

        Assert.Equal("CleanModFixture", report.AssemblyName);
        Assert.True(report.IsSmapiMod);
        Assert.Null(report.Manifest);
        Assert.Null(report.ManifestEntryDllMatches);
        Assert.Contains(report.Issues, issue => issue.Code == "MANIFEST_INVALID" && issue.Severity == IssueSeverity.Warning);
        Assert.Equal(CompatibilityLevel.Amber, report.CompatibilityLevel);
    }

    [Fact]
    public void Analyze_WithManifestMissingEntryDll_AddsWarning()
    {
        using var temporary = new TemporaryDirectory();
        CopyCleanFixtureTo(temporary.Path);
        File.WriteAllText(
            Path.Combine(temporary.Path, "manifest.json"),
            """
            {
              "Name": "Content Pack",
              "UniqueID": "UnitTester.ContentPack"
            }
            """);

        var report = new ModAnalyzer().Analyze(Path.Combine(temporary.Path, "CleanModFixture.dll"));

        Assert.NotNull(report.Manifest);
        Assert.Null(report.Manifest.EntryDll);
        Assert.Null(report.ManifestEntryDllMatches);
        Assert.Contains(report.Issues, issue => issue.Code == "MANIFEST_NO_ENTRY_DLL" && issue.Severity == IssueSeverity.Warning);
    }

    [Fact]
    public void Report_JsonSerialization_RoundTripsWithStringEnums()
    {
        var report = new ModAnalyzer().Analyze(RichFixturePath);
        var json = JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true });

        using var document = JsonDocument.Parse(json);
        Assert.Equal("Red", document.RootElement.GetProperty("CompatibilityLevel").GetString());
        Assert.True(document.RootElement.GetProperty("UsesReflectionEmit").GetBoolean());
        Assert.Equal(4, document.RootElement.GetProperty("HarmonyPatches").GetArrayLength());
        Assert.Contains("\"Kind\": \"Postfix\"", json);

        var roundTrip = JsonSerializer.Deserialize<ModAnalysisReport>(json);
        Assert.NotNull(roundTrip);
        Assert.Equal(report.AssemblyPath, roundTrip.AssemblyPath);
        Assert.Equal(report.AssemblyName, roundTrip.AssemblyName);
        Assert.Equal(report.TargetFrameworkAttribute, roundTrip.TargetFrameworkAttribute);
        Assert.Equal(report.IsSmapiMod, roundTrip.IsSmapiMod);
        Assert.Equal(report.ReferencesSmapi, roundTrip.ReferencesSmapi);
        Assert.Equal(report.ModTypes.Count, roundTrip.ModTypes.Count);
        Assert.Equal(report.HasEntryMethod, roundTrip.HasEntryMethod);
        Assert.Equal(report.EntryType, roundTrip.EntryType);
        Assert.Equal(report.ReferencedAssemblies, roundTrip.ReferencedAssemblies);
        Assert.Equal(report.HarmonyPatches.Count, roundTrip.HarmonyPatches.Count);
        Assert.Equal(report.DynamicHarmonyCalls.Count, roundTrip.DynamicHarmonyCalls.Count);
        Assert.Equal(report.UsesReflectionEmit, roundTrip.UsesReflectionEmit);
        Assert.Equal(report.PInvokeImports.Count, roundTrip.PInvokeImports.Count);
        Assert.Equal(report.UnsupportedApis.Count, roundTrip.UnsupportedApis.Count);
        Assert.Equal(report.UsesAsync, roundTrip.UsesAsync);
        Assert.Equal(report.UsesThreads, roundTrip.UsesThreads);
        Assert.Equal(report.UsesFileIo, roundTrip.UsesFileIo);
        Assert.Equal(report.UsesSocket, roundTrip.UsesSocket);
        Assert.Equal(report.UsesHttp, roundTrip.UsesHttp);
        Assert.Equal(report.CompatibilityLevel, roundTrip.CompatibilityLevel);
        Assert.Equal(report.Issues, roundTrip.Issues);
    }

    private static void CopyCleanFixtureTo(string destinationDirectory)
    {
        var sourceDirectory = Path.GetDirectoryName(CleanFixturePath)!;
        foreach (var fileName in new[] { "CleanModFixture.dll", "StardewModdingAPI.dll", "0Harmony.dll" })
        {
            File.Copy(Path.Combine(sourceDirectory, fileName), Path.Combine(destinationDirectory, fileName));
        }
    }
}
