using System.Text.Json;
using Xunit;

namespace StardewMAPI.Nx.Cli.Tests;

public sealed class GameAndModsInspectTests
{
    [Fact]
    public async Task GameInspect_HumanOutput_PrintsCleanVersionAndModScan()
    {
        using var temp = new TemporaryDirectory();
        var game = TestFixtures.CreateGameInstall(temp, version: "1.6.15");
        var modsRoot = Path.Combine(game, "Mods");
        TestFixtures.CreateCleanMod(modsRoot, "CleanMod", "Test.CleanMod", name: "Clean Mod");

        var result = await CliRunner.RunAsync("game", "inspect", "--path", game);

        Assert.Equal(0, result.ExitCode);
        Assert.Contains("1.6.15", result.StdOut);
        Assert.DoesNotContain("1.6.15,", result.StdOut);
        Assert.Contains("Stardew Valley.dll", result.StdOut);
        Assert.Contains("Manifests", result.StdOut);
        Assert.Contains("Clean Mod", result.StdOut);
    }

    [Fact]
    public async Task GameInspect_Json_ContainsCoreValidationChecksAndMods()
    {
        using var temp = new TemporaryDirectory();
        var game = TestFixtures.CreateGameInstall(temp, version: "1.6.15");
        var modsRoot = temp.CreateDirectory("mods");
        TestFixtures.CreateCleanMod(modsRoot, "CleanMod", "Test.CleanMod", name: "Clean Mod");

        var result = await CliRunner.RunAsync("game", "inspect", "--path", game, "--mods", modsRoot, "--json");

        Assert.Equal(0, result.ExitCode);
        using var document = result.ParseJson();
        var root = document.RootElement;
        Assert.True(root.GetProperty("Success").GetBoolean());

        var gameElement = root.GetProperty("Game");
        Assert.True(gameElement.GetProperty("IsValid").GetBoolean());
        Assert.Equal("1.6.15", gameElement.GetProperty("DetectedVersion").GetString());
        Assert.Equal("Stardew Valley.deps.json", gameElement.GetProperty("VersionSource").GetString());
        var checks = gameElement.GetProperty("Checks").EnumerateArray().ToArray();
        var dllCheck = checks.Single(check => check.GetProperty("Name").GetString() == "Stardew Valley.dll");
        Assert.True(dllCheck.GetProperty("Present").GetBoolean());
        Assert.True(dllCheck.GetProperty("SizeBytes").GetInt64() > 0);

        var mods = root.GetProperty("Mods");
        Assert.Equal(1, mods.GetProperty("ManifestCount").GetInt32());
        Assert.Equal(1, mods.GetProperty("TotalEntries").GetInt32());
        Assert.Equal("Test.CleanMod", mods.GetProperty("Mods")[0].GetProperty("UniqueId").GetString());
    }

    [Fact]
    public async Task GameInspect_MissingDirectory_ReturnsExitOneWithErrors()
    {
        using var temp = new TemporaryDirectory();
        var missing = temp.PathOf("missing-game");

        var result = await CliRunner.RunAsync("game", "inspect", "--path", missing, "--json");

        Assert.Equal(1, result.ExitCode);
        using var document = result.ParseJson();
        var root = document.RootElement;
        Assert.False(root.GetProperty("Success").GetBoolean());
        Assert.False(root.GetProperty("Game").GetProperty("IsValid").GetBoolean());
        Assert.NotEmpty(root.GetProperty("Errors").EnumerateArray().ToArray());
    }

    [Theory]
    [InlineData("1.6.15", "1.6.15")]
    [InlineData("1.6.15, , 24356,", "1.6.15")]
    [InlineData("1.6.15.24356", "1.6.15.24356")]
    [InlineData("  v1.6.15  ", "1.6.15")]
    public void GameInspector_NormalizeVersion_ReturnsCleanString(string input, string expected)
    {
        Assert.Equal(expected, GameInspector.NormalizeVersion(input));
    }

    [Fact]
    public void GameInspector_NormalizeVersion_NullOrWhitespaceReturnsNull()
    {
        Assert.Null(GameInspector.NormalizeVersion(null));
        Assert.Null(GameInspector.NormalizeVersion("   "));
    }

    [Fact]
    public async Task ModsInspect_Json_ReportsCoreDiscoveredModsAndContentPacks()
    {
        using var temp = new TemporaryDirectory();
        var modsRoot = temp.CreateDirectory("mods");
        TestFixtures.CreateCleanMod(modsRoot, "CleanMod", "Test.CleanMod", name: "Clean Mod");
        TestFixtures.CreateContentPack(modsRoot, "Pack", "Test.Pack", name: "Test Pack");

        var result = await CliRunner.RunAsync("mods", "inspect", "--mods", modsRoot, "--json");

        Assert.Equal(0, result.ExitCode);
        using var document = result.ParseJson();
        var root = document.RootElement;
        Assert.True(root.GetProperty("Success").GetBoolean());
        var mods = root.GetProperty("Mods");
        Assert.Equal(2, mods.GetProperty("TotalEntries").GetInt32());
        Assert.Equal(2, mods.GetProperty("ManifestCount").GetInt32());
        Assert.Equal(1, mods.GetProperty("ContentPackCount").GetInt32());
        Assert.Equal(0, mods.GetProperty("InvalidManifestCount").GetInt32());

        var entries = mods.GetProperty("Mods").EnumerateArray().ToArray();
        var clean = entries.Single(entry => entry.GetProperty("UniqueId").GetString() == "Test.CleanMod");
        Assert.True(clean.GetProperty("ManifestValid").GetBoolean());
        Assert.Equal("CleanModFixture.dll", clean.GetProperty("EntryDll").GetString());
        Assert.True(clean.GetProperty("EntryDllPresent").GetBoolean());
        var pack = entries.Single(entry => entry.GetProperty("UniqueId").GetString() == "Test.Pack");
        Assert.Equal("Test.Lib", pack.GetProperty("ContentPackFor").GetString());
    }

    [Fact]
    public async Task ModsInspect_MissingRoot_ReturnsExitOneWithWarning()
    {
        using var temp = new TemporaryDirectory();
        var missing = temp.PathOf("missing-mods");

        var result = await CliRunner.RunAsync("mods", "inspect", "--mods", missing);

        Assert.Equal(1, result.ExitCode);
        Assert.Contains("Mods root not found:", result.StdOut);
    }
}
