using System.Text.Json;
using Xunit;

namespace StardewMAPI.Nx.Cli.Tests;

public sealed class AnalyzeTests
{
    [Fact]
    public async Task Analyze_CleanAndRichMods_JsonReportsFullSummariesAndExitsZero()
    {
        using var temp = new TemporaryDirectory();
        var modsRoot = temp.CreateDirectory("mods");
        TestFixtures.CreateCleanMod(modsRoot, "CleanMod", "Test.Clean", name: "Clean Mod");
        TestFixtures.CreateRichMod(modsRoot, "RichMod", "Test.Rich", name: "Rich Mod");

        var result = await CliRunner.RunAsync("analyze", "--mods", modsRoot, "--json", "-");

        Assert.Equal(0, result.ExitCode);
        using var document = result.ParseJson();
        var root = document.RootElement;
        Assert.True(root.GetProperty("Success").GetBoolean());
        Assert.False(root.GetProperty("IncludeInformationalIssues").GetBoolean());

        var summary = root.GetProperty("Summary");
        Assert.Equal(2, summary.GetProperty("Total").GetInt32());
        Assert.Equal(1, summary.GetProperty("Green").GetInt32());
        Assert.Equal(0, summary.GetProperty("Amber").GetInt32());
        Assert.Equal(1, summary.GetProperty("Red").GetInt32());
        Assert.Equal(0, summary.GetProperty("Unknown").GetInt32());
        Assert.Equal(5, summary.GetProperty("HarmonyPatches").GetInt32());
        Assert.Equal(3, summary.GetProperty("DynamicHarmonyCalls").GetInt32());
        Assert.Equal(1, summary.GetProperty("ReflectionEmit").GetInt32());
        Assert.Equal(2, summary.GetProperty("PInvokeImports").GetInt32());
        Assert.True(summary.GetProperty("UnsupportedApis").GetInt32() >= 6);
        var redMods = summary.GetProperty("RedMods").EnumerateArray().Select(static element => element.GetString()).ToArray();
        Assert.Equal(new string?[] { "Rich Mod" }, redMods);
        Assert.Empty(summary.GetProperty("AmberMods").EnumerateArray().ToArray());
        Assert.Equal(2, summary.GetProperty("Mods").GetArrayLength());

        var reports = root.GetProperty("Reports").EnumerateArray().ToArray();
        Assert.Equal(2, reports.Length);

        var rich = reports.Single(report => report.GetProperty("Manifest").GetProperty("Name").GetString() == "Rich Mod");
        Assert.Equal("Red", rich.GetProperty("CompatibilityLevel").GetString());
        Assert.True(rich.GetProperty("UsesReflectionEmit").GetBoolean());
        Assert.True(rich.GetProperty("UsesDynamicMethod").GetBoolean());
        Assert.True(rich.GetProperty("UsesTypeBuilder").GetBoolean());
        Assert.True(rich.GetProperty("UsesAssemblyBuilder").GetBoolean());
        Assert.Equal(4, rich.GetProperty("HarmonyPatches").GetArrayLength());
        Assert.Equal(3, rich.GetProperty("DynamicHarmonyCalls").GetArrayLength());
        Assert.Equal(2, rich.GetProperty("PInvokeImports").GetArrayLength());
        Assert.True(rich.GetProperty("UnsupportedApis").GetArrayLength() >= 6);
        Assert.True(rich.GetProperty("ManifestEntryDllMatches").GetBoolean());
        Assert.Equal("Test.Rich", rich.GetProperty("Manifest").GetProperty("UniqueId").GetString());
        var richIssues = rich.GetProperty("Issues").EnumerateArray().ToArray();
        Assert.Contains(richIssues, static issue => issue.GetProperty("Code").GetString() == "DYNAMIC_CODE");
        Assert.DoesNotContain(richIssues, static issue => issue.GetProperty("Severity").GetString() == "Info");

        var clean = reports.Single(report => report.GetProperty("Manifest").GetProperty("Name").GetString() == "Clean Mod");
        Assert.Equal("Green", clean.GetProperty("CompatibilityLevel").GetString());
        Assert.Equal(1, clean.GetProperty("HarmonyPatches").GetArrayLength());
        Assert.Equal(0, clean.GetProperty("DynamicHarmonyCalls").GetArrayLength());
        Assert.False(clean.GetProperty("UsesReflectionEmit").GetBoolean());
        Assert.Equal(0, clean.GetProperty("Issues").GetArrayLength());
    }

    [Fact]
    public async Task Analyze_Verbose_IncludesInformationalIssues()
    {
        using var temp = new TemporaryDirectory();
        var modsRoot = temp.CreateDirectory("mods");
        TestFixtures.CreateRichMod(modsRoot, "RichMod", "Test.Rich", name: "Rich Mod");

        var result = await CliRunner.RunAsync("analyze", "--mods", modsRoot, "--json", "-", "--verbose");

        Assert.Equal(0, result.ExitCode);
        using var document = result.ParseJson();
        var root = document.RootElement;
        Assert.True(root.GetProperty("IncludeInformationalIssues").GetBoolean());
        var report = Assert.Single(root.GetProperty("Reports").EnumerateArray().ToArray());
        var issues = report.GetProperty("Issues").EnumerateArray().ToArray();
        Assert.Contains(issues, static issue => issue.GetProperty("Severity").GetString() == "Info" && issue.GetProperty("Code").GetString() == "INFO_ASYNC");
        Assert.True(root.GetProperty("Summary").GetProperty("Info").GetInt32() > 0);
    }

    [Fact]
    public async Task Analyze_DirectAssemblyOptionAndPositionalPath_ProduceSingleReport()
    {
        var cleanDll = TestFixtures.CleanFixtureAssemblyPath;

        var optionResult = await CliRunner.RunAsync("analyze", "--assembly", cleanDll, "--json", "-");
        Assert.Equal(0, optionResult.ExitCode);
        using (var document = optionResult.ParseJson())
        {
            var root = document.RootElement;
            var report = Assert.Single(root.GetProperty("Reports").EnumerateArray().ToArray());
            Assert.Equal("Green", report.GetProperty("CompatibilityLevel").GetString());
            Assert.Equal("CleanModFixture", report.GetProperty("AssemblyName").GetString());
            Assert.Equal(Path.GetFullPath(cleanDll), report.GetProperty("AssemblyPath").GetString());
            Assert.Equal(1, root.GetProperty("Summary").GetProperty("Total").GetInt32());
            Assert.Equal(1, root.GetProperty("Summary").GetProperty("Green").GetInt32());
        }

        var positionalResult = await CliRunner.RunAsync("analyze", "--json", "-", "--", cleanDll);
        Assert.Equal(0, positionalResult.ExitCode);
        using (var document = positionalResult.ParseJson())
        {
            var root = document.RootElement;
            var report = Assert.Single(root.GetProperty("Reports").EnumerateArray().ToArray());
            Assert.Equal("Green", report.GetProperty("CompatibilityLevel").GetString());
        }
    }

    [Fact]
    public async Task Analyze_HumanOutput_ListsCompatibilityAndFindingCounts()
    {
        using var temp = new TemporaryDirectory();
        var modsRoot = temp.CreateDirectory("mods");
        TestFixtures.CreateCleanMod(modsRoot, "CleanMod", "Test.Clean", name: "Clean Mod");
        TestFixtures.CreateRichMod(modsRoot, "RichMod", "Test.Rich", name: "Rich Mod");

        var result = await CliRunner.RunAsync("analyze", "--mods", modsRoot);

        Assert.Equal(0, result.ExitCode);
        Assert.Contains("COMPAT", result.StdOut);
        Assert.Contains("Green", result.StdOut);
        Assert.Contains("Red", result.StdOut);
        Assert.Contains("HARMONY", result.StdOut);
        Assert.Contains("DYN HARMONY", result.StdOut);
        Assert.Contains("REFLECT.EMIT", result.StdOut);
        Assert.Contains("PINVOKE", result.StdOut);
        Assert.Contains("UNSUPPORTED", result.StdOut);
        Assert.Contains("Rich Mod", result.StdOut);
        Assert.Contains("Unsupported APIs", result.StdOut);
        Assert.Contains("Analysis completed", result.StdOut);
    }

    [Fact]
    public async Task Analyze_MissingModsRoot_ReturnsExitOneWithIoError()
    {
        using var temp = new TemporaryDirectory();
        var missing = temp.PathOf("missing-mods");

        var result = await CliRunner.RunAsync("analyze", "--mods", missing, "--json", "-");

        Assert.Equal(1, result.ExitCode);
        using var document = result.ParseJson();
        var root = document.RootElement;
        Assert.False(root.GetProperty("Success").GetBoolean());
        var errors = root.GetProperty("Errors").EnumerateArray().Select(static element => element.GetString() ?? string.Empty).ToArray();
        Assert.Contains(errors, static error => error.Contains("Mod root directory was not found", StringComparison.Ordinal));
        Assert.Equal(0, root.GetProperty("Summary").GetProperty("Total").GetInt32());
    }

    [Fact]
    public async Task Analyze_MissingDirectAssembly_ReturnsExitOneWithFileNotFoundReport()
    {
        using var temp = new TemporaryDirectory();
        var missingDll = temp.PathOf("missing/nope.dll");

        var result = await CliRunner.RunAsync("analyze", "--assembly", missingDll, "--json", "-");

        Assert.Equal(1, result.ExitCode);
        using var document = result.ParseJson();
        var root = document.RootElement;
        Assert.False(root.GetProperty("Success").GetBoolean());
        var report = Assert.Single(root.GetProperty("Reports").EnumerateArray().ToArray());
        Assert.Equal("Unknown", report.GetProperty("CompatibilityLevel").GetString());
        Assert.Contains(
            report.GetProperty("Issues").EnumerateArray(),
            static issue => issue.GetProperty("Code").GetString() == "FILE_NOT_FOUND");
        var errors = root.GetProperty("Errors").EnumerateArray().Select(static element => element.GetString() ?? string.Empty).ToArray();
        Assert.Contains(errors, static error => error.Contains("was not found", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Analyze_NoTargets_ReturnsUsageErrorExitTwo()
    {
        var result = await CliRunner.RunAsync("analyze");

        Assert.Equal(2, result.ExitCode);
        Assert.Contains("Provide at least one mod directory", result.StdErr);
    }

    [Fact]
    public async Task Analyze_JsonToFile_WritesJsonAndPrintsTable()
    {
        using var temp = new TemporaryDirectory();
        var modsRoot = temp.CreateDirectory("mods");
        TestFixtures.CreateCleanMod(modsRoot, "CleanMod", "Test.Clean", name: "Clean Mod");
        TestFixtures.CreateRichMod(modsRoot, "RichMod", "Test.Rich", name: "Rich Mod");
        var jsonPath = temp.PathOf("reports/analyze.json");

        var result = await CliRunner.RunAsync("analyze", "--mods", modsRoot, "--json", jsonPath);

        Assert.Equal(0, result.ExitCode);
        Assert.True(File.Exists(jsonPath));
        Assert.Contains("Compatibility", result.StdOut);
        Assert.Contains("Analysis completed", result.StdOut);
        using var document = JsonDocument.Parse(File.ReadAllText(jsonPath));
        var root = document.RootElement;
        Assert.Equal(2, root.GetProperty("Reports").GetArrayLength());
        Assert.Equal(1, root.GetProperty("Summary").GetProperty("Red").GetInt32());
        Assert.Contains("Rich Mod", root.GetProperty("Summary").GetProperty("RedMods").EnumerateArray().Select(static element => element.GetString()));
    }
}
