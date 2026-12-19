using System.Text.Json;
using Xunit;

namespace StardewMAPI.Nx.Cli.Tests;

public sealed class ModsValidateTests
{
    private const string RequiresLib = """[{"UniqueID":"Test.Lib","MinimumVersion":"1.0.0"}]""";

    [Fact]
    public async Task ModsValidate_ValidGraphWithOptionalMissingDependency_PassesWithFullReport()
    {
        using var temp = new TemporaryDirectory();
        var modsRoot = temp.CreateDirectory("mods");
        TestFixtures.CreateCleanMod(modsRoot, "Lib", "Test.Lib", version: "1.2.0", name: "Library Mod");
        TestFixtures.CreateCleanMod(modsRoot, "Addon", "Test.Addon", version: "1.0.0", dependenciesJson: RequiresLib, name: "Addon Mod");
        TestFixtures.CreateCleanMod(
            modsRoot,
            "OptionalAddon",
            "Test.Optional",
            version: "1.0.0",
            dependenciesJson: """[{"UniqueID":"Missing.Optional","IsRequired":false}]""",
            name: "Optional Addon");

        var result = await CliRunner.RunAsync("mods", "validate", "--mods", modsRoot, "--json", "-");

        Assert.Equal(0, result.ExitCode);
        using var document = result.ParseJson();
        var root = document.RootElement;
        Assert.True(root.GetProperty("Success").GetBoolean());
        Assert.True(root.GetProperty("AnalysisRan").GetBoolean());

        var mods = root.GetProperty("Mods");
        var counts = mods.GetProperty("Counts");
        Assert.Equal(3, counts.GetProperty("LoadedMods").GetInt32());
        Assert.Equal(0, counts.GetProperty("ContentPacks").GetInt32());
        Assert.Equal(0, counts.GetProperty("SkippedMods").GetInt32());
        Assert.Equal(0, counts.GetProperty("Errors").GetInt32());
        Assert.Empty(mods.GetProperty("Errors").EnumerateArray().ToArray());

        var loadOrder = mods.GetProperty("LoadOrder").EnumerateArray().Select(static element => element.GetProperty("UniqueId").GetString()).ToArray();
        Assert.Equal(3, loadOrder.Length);
        Assert.True(Array.IndexOf(loadOrder, "Test.Lib") < Array.IndexOf(loadOrder, "Test.Addon"));

        var warnings = root.GetProperty("Warnings").EnumerateArray().Select(static element => element.GetString() ?? string.Empty).ToArray();
        Assert.Contains(warnings, static warning => warning.Contains("optional dependency 'Missing.Optional' which is not installed", StringComparison.Ordinal));

        var analysis = root.GetProperty("Analysis");
        Assert.Equal(3, analysis.GetProperty("Total").GetInt32());
        Assert.Equal(3, analysis.GetProperty("Green").GetInt32());
        Assert.Equal(0, analysis.GetProperty("Red").GetInt32());
    }

    [Fact]
    public async Task ModsValidate_MissingRequiredDependency_ReturnsExitOne()
    {
        using var temp = new TemporaryDirectory();
        var modsRoot = temp.CreateDirectory("mods");
        TestFixtures.CreateCleanMod(
            modsRoot,
            "Broken",
            "Test.Broken",
            dependenciesJson: """[{"UniqueID":"Missing.Required","MinimumVersion":"1.0.0"}]""");

        var result = await CliRunner.RunAsync("mods", "validate", "--mods", modsRoot, "--skip-analyze", "--json", "-");

        Assert.Equal(1, result.ExitCode);
        using var document = result.ParseJson();
        var root = document.RootElement;
        Assert.False(root.GetProperty("Success").GetBoolean());
        Assert.False(root.GetProperty("AnalysisRan").GetBoolean());

        var errors = root.GetProperty("Errors").EnumerateArray().Select(static element => element.GetString() ?? string.Empty).ToArray();
        Assert.Contains(errors, static error => error.Contains("Missing required dependency 'Missing.Required'", StringComparison.Ordinal));
        Assert.Contains(errors, static error => error.Contains("minimum version 1.0.0", StringComparison.Ordinal));

        var skipped = root.GetProperty("Mods").GetProperty("SkippedMods").EnumerateArray().ToArray();
        var skippedMod = Assert.Single(skipped);
        Assert.Equal("Test.Broken", skippedMod.GetProperty("UniqueId").GetString());
        Assert.Contains("Missing required dependency 'Missing.Required'", skippedMod.GetProperty("Reason").GetString());
        Assert.Equal(1, root.GetProperty("Mods").GetProperty("Counts").GetProperty("SkippedMods").GetInt32());
    }

    [Fact]
    public async Task ModsValidate_VersionMismatch_ReturnsExitOneWithVersionError()
    {
        using var temp = new TemporaryDirectory();
        var modsRoot = temp.CreateDirectory("mods");
        TestFixtures.CreateCleanMod(modsRoot, "Lib", "Test.Lib", version: "1.0.0");
        TestFixtures.CreateCleanMod(
            modsRoot,
            "Addon",
            "Test.Addon",
            dependenciesJson: """[{"UniqueID":"Test.Lib","MinimumVersion":"2.0.0"}]""");

        var result = await CliRunner.RunAsync("mods", "validate", "--mods", modsRoot, "--skip-analyze", "--json", "-");

        Assert.Equal(1, result.ExitCode);
        using var document = result.ParseJson();
        var root = document.RootElement;
        Assert.False(root.GetProperty("Success").GetBoolean());
        var errors = root.GetProperty("Errors").EnumerateArray().Select(static element => element.GetString() ?? string.Empty).ToArray();
        Assert.Contains(errors, static error => error.Contains("Requires dependency 'Test.Lib' >= 2.0.0, but version 1.0.0 is installed.", StringComparison.Ordinal));
        Assert.Equal(1, root.GetProperty("Mods").GetProperty("Counts").GetProperty("LoadedMods").GetInt32());
        Assert.Equal(1, root.GetProperty("Mods").GetProperty("Counts").GetProperty("SkippedMods").GetInt32());
    }

    [Fact]
    public async Task ModsValidate_DependencyCycle_ReturnsExitOneWithCycleError()
    {
        using var temp = new TemporaryDirectory();
        var modsRoot = temp.CreateDirectory("mods");
        TestFixtures.CreateCleanMod(modsRoot, "CycleA", "Test.CycleA", dependenciesJson: """[{"UniqueID":"Test.CycleB"}]""");
        TestFixtures.CreateCleanMod(modsRoot, "CycleB", "Test.CycleB", dependenciesJson: """[{"UniqueID":"Test.CycleA"}]""");

        var result = await CliRunner.RunAsync("mods", "validate", "--mods", modsRoot, "--skip-analyze", "--json", "-");

        Assert.Equal(1, result.ExitCode);
        using var document = result.ParseJson();
        var root = document.RootElement;
        Assert.False(root.GetProperty("Success").GetBoolean());
        var errors = root.GetProperty("Errors").EnumerateArray().Select(static element => element.GetString() ?? string.Empty).ToArray();
        Assert.Contains(errors, static error => error.Contains("Dependency cycle detected", StringComparison.Ordinal));
        Assert.Equal(2, root.GetProperty("Mods").GetProperty("SkippedMods").GetArrayLength());
    }

    [Fact]
    public async Task ModsValidate_InvalidManifest_ReturnsExitOneAndWarns()
    {
        using var temp = new TemporaryDirectory();
        var modsRoot = temp.CreateDirectory("mods");
        TestFixtures.CreateCleanMod(modsRoot, "Good", "Test.Good", name: "Good Mod");
        temp.CreateFile("mods/Bad/manifest.json", "{ this is not valid json");

        var result = await CliRunner.RunAsync("mods", "validate", "--mods", modsRoot, "--skip-analyze", "--json", "-");

        Assert.Equal(1, result.ExitCode);
        using var document = result.ParseJson();
        var root = document.RootElement;
        Assert.False(root.GetProperty("Success").GetBoolean());
        var errors = root.GetProperty("Errors").EnumerateArray().Select(static element => element.GetString() ?? string.Empty).ToArray();
        Assert.Contains(errors, static error => error.Contains("Invalid mod", StringComparison.Ordinal));
        var warnings = root.GetProperty("Warnings").EnumerateArray().Select(static element => element.GetString() ?? string.Empty).ToArray();
        Assert.Contains(warnings, static warning => warning.Contains("is invalid", StringComparison.Ordinal));
        Assert.Equal(1, root.GetProperty("Mods").GetProperty("Counts").GetProperty("LoadedMods").GetInt32());
        Assert.Equal(1, root.GetProperty("Mods").GetProperty("Counts").GetProperty("SkippedMods").GetInt32());
    }

    [Fact]
    public async Task ModsValidate_DuplicateUniqueId_IsReportedAsWarning()
    {
        using var temp = new TemporaryDirectory();
        var modsRoot = temp.CreateDirectory("mods");
        TestFixtures.CreateCleanMod(modsRoot, "DupeA", "Test.Dupe", name: "Dupe A");
        TestFixtures.CreateCleanMod(modsRoot, "DupeB", "Test.Dupe", name: "Dupe B");

        var result = await CliRunner.RunAsync("mods", "validate", "--mods", modsRoot, "--skip-analyze", "--json", "-");

        Assert.Equal(0, result.ExitCode);
        using var document = result.ParseJson();
        var root = document.RootElement;
        Assert.True(root.GetProperty("Success").GetBoolean());
        var warnings = root.GetProperty("Warnings").EnumerateArray().Select(static element => element.GetString() ?? string.Empty).ToArray();
        Assert.Contains(warnings, static warning => warning.Contains("Duplicate mod UniqueID 'Test.Dupe'", StringComparison.Ordinal));
        Assert.Equal(1, root.GetProperty("Mods").GetProperty("Counts").GetProperty("LoadedMods").GetInt32());
    }

    [Fact]
    public async Task ModsValidate_WithGameOption_ValidatesGamePath()
    {
        using var temp = new TemporaryDirectory();
        var game = TestFixtures.CreateGameInstall(temp, version: "1.6.15");
        var modsRoot = temp.CreateDirectory("mods");
        TestFixtures.CreateCleanMod(modsRoot, "Good", "Test.Good", name: "Good Mod");

        var validResult = await CliRunner.RunAsync("mods", "validate", "--mods", modsRoot, "--game", game, "--skip-analyze", "--json", "-");
        Assert.Equal(0, validResult.ExitCode);
        using (var document = validResult.ParseJson())
        {
            var root = document.RootElement;
            Assert.True(root.GetProperty("Success").GetBoolean());
            var gameElement = root.GetProperty("Game");
            Assert.True(gameElement.GetProperty("IsValid").GetBoolean());
            Assert.Equal("1.6.15", gameElement.GetProperty("DetectedVersion").GetString());
        }

        var missingGame = temp.PathOf("no-such-game");
        var invalidResult = await CliRunner.RunAsync("mods", "validate", "--mods", modsRoot, "--game", missingGame, "--skip-analyze", "--json", "-");
        Assert.Equal(1, invalidResult.ExitCode);
        using (var document = invalidResult.ParseJson())
        {
            var root = document.RootElement;
            Assert.False(root.GetProperty("Success").GetBoolean());
            Assert.False(root.GetProperty("Game").GetProperty("IsValid").GetBoolean());
            var errors = root.GetProperty("Errors").EnumerateArray().Select(static element => element.GetString() ?? string.Empty).ToArray();
            Assert.Contains(errors, static error => error.Contains("not found", StringComparison.Ordinal));
        }
    }

    [Fact]
    public async Task ModsValidate_JsonToFile_WritesFileAndPrintsHumanOutput()
    {
        using var temp = new TemporaryDirectory();
        var game = TestFixtures.CreateGameInstall(temp, version: "1.6.15");
        var modsRoot = temp.CreateDirectory("mods");
        TestFixtures.CreateCleanMod(modsRoot, "Lib", "Test.Lib", version: "1.0.0", name: "Library Mod");
        var jsonPath = temp.PathOf("reports/validate.json");

        var result = await CliRunner.RunAsync("mods", "validate", "--mods", modsRoot, "--game", game, "--json", jsonPath);

        Assert.Equal(0, result.ExitCode);
        Assert.True(File.Exists(jsonPath));
        Assert.Contains("Load order", result.StdOut);
        Assert.Contains("Mods validation passed", result.StdOut);
        Assert.Contains("Analysis", result.StdOut);
        using var document = JsonDocument.Parse(File.ReadAllText(jsonPath));
        var root = document.RootElement;
        Assert.True(root.GetProperty("Success").GetBoolean());
        Assert.Equal(1, root.GetProperty("Mods").GetProperty("Counts").GetProperty("LoadedMods").GetInt32());
        Assert.Equal(1, root.GetProperty("Analysis").GetProperty("Green").GetInt32());
    }
}
