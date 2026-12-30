using StardewMAPI.Nx.GamePatcher;
using Xunit;

namespace StardewMAPI.Nx.GamePatcher.Tests;

public sealed class CatalogAndJsonTests
{
    private static readonly string[] ExpectedPassIds =
    [
        "disable-local-multiplayer-init",
        "disable-deepcloner",
        "disable-keyboard-dispatcher",
        "disable-process-kill",
        "stub-sdk",
        "disable-clipboard",
        "switch-controller-glyphs",
        "noop-screenshot",
        "disable-lz4-compression",
        "disable-newtonsoft-dynamic-delegates",
        "add-item-should-serialize-overrides",
        "loading-screen",
        "register-baked-content-readers",
        "nsp-content-root",
        "use-managed-mod-content-images",
        "smapi-lazy-tilesheet-probe",
        "compress-saves-zlib",
        "json-saves",
        "save-timing",
        "fps-profile",
        "switch-osk",
        "xtile-draw-cache",
        "content-cache",
        "npc-update-lod",
        "aot-jit-shim",
    ];

    [Fact]
    public void Passes_AreInCatalogOrder_WithCompleteDefinitions()
    {
        Assert.Equal(ExpectedPassIds, GamePatcher.Passes.Select(pass => pass.Id).ToArray());
        Assert.Equal(ExpectedPassIds.Length, GamePatcher.Passes.Select(pass => pass.Id).Distinct(StringComparer.Ordinal).Count());

        foreach (GamePatchDefinition definition in GamePatcher.Passes)
        {
            Assert.False(string.IsNullOrWhiteSpace(definition.Title));
            Assert.False(string.IsNullOrWhiteSpace(definition.Description));
            Assert.False(string.IsNullOrWhiteSpace(definition.Target));
            Assert.False(string.IsNullOrWhiteSpace(definition.Notes));
            Assert.True(Enum.IsDefined(definition.Risk));
            Assert.Matches("^[a-z0-9]+(-[a-z0-9]+)*$", definition.Id);
        }

        Assert.All(
            GamePatcher.Passes.Where(pass => pass.Id is not ("disable-newtonsoft-dynamic-delegates" or "use-managed-mod-content-images" or "smapi-lazy-tilesheet-probe" or "xtile-draw-cache")),
            pass => Assert.Null(pass.TargetAssembly));
        GamePatchDefinition xtile = GamePatcher.Passes.Single(pass => pass.Id == "xtile-draw-cache");
        Assert.Equal("xTile", xtile.TargetAssembly);
        Assert.Equal("xTile", GamePatchCatalog.XtileAssemblyName);
        GamePatchDefinition newtonsoft = GamePatcher.Passes.Single(pass => pass.Id == "disable-newtonsoft-dynamic-delegates");
        Assert.Equal("Newtonsoft.Json", newtonsoft.TargetAssembly);
        Assert.Equal("Newtonsoft.Json", GamePatchCatalog.NewtonsoftJsonAssemblyName);
        GamePatchDefinition modContent = GamePatcher.Passes.Single(pass => pass.Id == "use-managed-mod-content-images");
        Assert.Equal("StardewModdingAPI", modContent.TargetAssembly);
        Assert.Equal("StardewModdingAPI", GamePatchCatalog.StardewModdingApiAssemblyName);
        Assert.Equal("StardewMAPI.Nx.ModContent", GamePatchCatalog.ModContentImagesAssemblyName);
    }

    [Fact]
    public void Json_RoundTripsScanReport()
    {
        using var workspace = new TestWorkspace();
        string input = workspace.CopyFixtureToGameDirectory();

        GamePatchReport report = GamePatcher.Scan(input);
        Assert.Empty(report.Errors);

        string json = GamePatcherJson.Serialize(report);
        GamePatchReport? roundTripped = GamePatcherJson.Deserialize<GamePatchReport>(json);

        Assert.NotNull(roundTripped);
        Assert.Equal(json, GamePatcherJson.Serialize(roundTripped));
        Assert.Equal("scan", roundTripped.Operation);
        Assert.NotNull(roundTripped.Game);
        Assert.Equal(report.Game!.Sha256, roundTripped.Game!.Sha256);
        Assert.Equal(
            ExpectedPassIds.Where(id => id is not ("disable-newtonsoft-dynamic-delegates" or "register-baked-content-readers" or "nsp-content-root" or "use-managed-mod-content-images" or "smapi-lazy-tilesheet-probe" or "compress-saves-zlib" or "json-saves" or "save-timing" or "fps-profile" or "switch-osk" or "xtile-draw-cache" or "content-cache" or "aot-jit-shim")).ToArray(),
            roundTripped.Passes.Select(pass => pass.Id).ToArray());
        Assert.All(roundTripped.Passes, pass => Assert.Equal(GamePatchStatus.Available, pass.Status));
        Assert.All(roundTripped.Passes, pass => Assert.NotEmpty(pass.Changes));
        Assert.Null(roundTripped.Output);
        Assert.Equal(3, TestAssert.Pass(roundTripped, "disable-local-multiplayer-init").Changes.Count);
        Assert.StartsWith("66 instr:", TestAssert.Pass(roundTripped, "switch-controller-glyphs").Changes[0].After, StringComparison.Ordinal);
        Assert.Equal(7, TestAssert.Pass(roundTripped, "disable-lz4-compression").Changes.Count);
    }

    [Fact]
    public void Json_RoundTripsApplyReport_IncludingOutput()
    {
        using var workspace = new TestWorkspace();
        string input = workspace.CopyFixtureToGameDirectory();
        string outputDirectory = workspace.PathOf("out");

        GamePatchReport report = GamePatcher.Apply(input, outputDirectory);
        Assert.Empty(report.Errors);

        string json = GamePatcherJson.Serialize(report);
        GamePatchReport? roundTripped = GamePatcherJson.Deserialize<GamePatchReport>(json);

        Assert.NotNull(roundTripped);
        Assert.Equal(json, GamePatcherJson.Serialize(roundTripped));
        Assert.Equal("apply", roundTripped.Operation);
        Assert.All(roundTripped.Passes, pass => Assert.Equal(GamePatchStatus.Applied, pass.Status));
        Assert.NotNull(roundTripped.Output);
        Assert.Equal(report.Output!.AssemblyPath, roundTripped.Output!.AssemblyPath);
        Assert.Equal(report.Output.Sha256, roundTripped.Output.Sha256);
        Assert.Equal(report.Output.ModuleVersionId, roundTripped.Output.ModuleVersionId);
        Assert.True(roundTripped.Output.Verified);
        Assert.Equal(report.Game!.ModuleVersionId, roundTripped.Output.ModuleVersionId);
    }

    [Fact]
    public void Json_RoundTripsSetReport_WithPerAssemblyAndSummary()
    {
        using var workspace = new TestWorkspace();
        workspace.CopyFixtureToGameDirectory("Stardew Valley.dll");
        workspace.CopyNewtonsoftFixtureToGameDirectory();

        GamePatchSetReport report = GamePatcher.ScanAssemblies(workspace.PathOf("game"));
        Assert.Empty(report.Errors);

        string json = GamePatcherJson.Serialize(report);
        GamePatchSetReport? roundTripped = GamePatcherJson.Deserialize<GamePatchSetReport>(json);

        Assert.NotNull(roundTripped);
        Assert.Equal(json, GamePatcherJson.Serialize(roundTripped));
        Assert.Equal("scan", roundTripped.Operation);
        Assert.Equal(3, roundTripped.Assemblies.Count);
        Assert.Equal(["Stardew Valley", "Newtonsoft.Json", "xTile"], roundTripped.Assemblies.Select(assembly => assembly.TargetAssembly).ToArray());
        Assert.All(roundTripped.Assemblies.Where(assembly => assembly.TargetAssembly != "xTile"), assembly => Assert.True(assembly.Present));
        Assert.Equal(3, roundTripped.Summary.AssembliesTargeted);
        Assert.Equal(2, roundTripped.Summary.AssembliesPresent);
        Assert.Equal(0, roundTripped.Summary.AssembliesWritten);
        Assert.Equal(13, roundTripped.Summary.PassesAvailable);
        Assert.Equal(1, roundTripped.Summary.PassesSkipped);
        Assert.True(roundTripped.Succeeded);
        Assert.DoesNotContain("\"succeeded\"", json, StringComparison.Ordinal);
    }

    [Fact]
    public void Json_WriteFile_CreatesDirectoriesAndWritesUtf8WithoutBom()
    {
        using var workspace = new TestWorkspace();
        string input = workspace.CopyFixtureToGameDirectory();
        GamePatchReport report = GamePatcher.Scan(input);
        string path = workspace.PathOf("nested/reports/scan.json");

        GamePatcherJson.WriteFile(path, report);

        byte[] bytes = File.ReadAllBytes(path);
        Assert.False(bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF);
        GamePatchReport? loaded = GamePatcherJson.Deserialize<GamePatchReport>(File.ReadAllText(path));
        Assert.NotNull(loaded);
        Assert.Equal("scan", loaded.Operation);
        Assert.Equal(12, loaded.Passes.Count);
    }
}
