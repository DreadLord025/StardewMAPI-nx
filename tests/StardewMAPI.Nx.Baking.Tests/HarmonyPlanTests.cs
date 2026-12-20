using System.Text.Json;
using Xunit;

namespace StardewMAPI.Nx.Baking.Tests;

public sealed class HarmonyPlanTests
{
    [Fact]
    public void Generate_WithPascalCaseArrayPlan_CopiesNormalizesAndEmbedsPlan()
    {
        using var temp = new TempDirectory("plan-array");
        ModsRootFixture fixture = BakingTestData.CreateModsRoot(temp);
        string planPath = temp.CreateFile("input/patch-plan.json", BakingTestData.PascalCaseArrayPlanJson);
        string output = temp.PathOf("out");

        BakingResult result = BakedCatalogBuilder.Generate(new BakingOptions
        {
            ModRoots = [fixture.ModsRoot],
            OutputDirectory = output,
            SmapiAssemblyPath = BakingTestData.StubSmapiPath,
            PatchPlanPath = planPath,
        });

        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        Assert.NotNull(result.Manifest);
        Assert.Equal("patch-plan.json", result.Manifest!.PatchPlanPath);
        Assert.Equal(2, result.Manifest.PatchPlanEntryCount);
        Assert.Equal(
            ["BakedModCatalog.g.cs", "BakedModBootstrap.g.cs", "SwitchHostPaths.cs", "SwitchPlatformHost.cs", "SwitchHostBootstrap.cs", "BakedMods.csproj", "patch-plan.json", "baked-catalog.json"],
            result.Manifest.GeneratedFiles);
        Assert.NotNull(result.PatchPlanPath);
        Assert.True(File.Exists(result.PatchPlanPath));

        string copiedPlan = File.ReadAllText(result.PatchPlanPath!);
        Assert.DoesNotContain("\r\n", copiedPlan);
        Assert.EndsWith("\n", copiedPlan);
        using (JsonDocument document = JsonDocument.Parse(copiedPlan))
        {
            Assert.Equal(JsonValueKind.Array, document.RootElement.ValueKind);
            Assert.Equal(2, document.RootElement.GetArrayLength());
            JsonElement first = document.RootElement[0];
            Assert.Equal("a.alpha", first.GetProperty("ModId").GetString());
            Assert.Equal("Prefix", first.GetProperty("Kind").GetString());
            Assert.Equal("Applied", first.GetProperty("Status").GetString());
            Assert.Equal(500, first.GetProperty("Priority").GetInt32());
            Assert.Equal("StardewValley.Game1::Update(Microsoft.Xna.Framework.GameTime)", first.GetProperty("Target").GetString());
        }

        string source = File.ReadAllText(result.CatalogSourcePath!);
        Assert.Contains("public string HarmonyPlanJson => @\"", source);
        Assert.Contains(""" ""Kind"": ""Prefix"" """.Trim(), source);
        Assert.Contains(""" ""Status"": ""Unsupported"" """.Trim(), source);
        Assert.Contains("StardewValley.Game1::Update(Microsoft.Xna.Framework.GameTime)", source);

        BakedCatalogManifest? manifestFromDisk = BakingJson.DeserializeManifest(File.ReadAllText(result.ManifestPath!));
        Assert.NotNull(manifestFromDisk);
        Assert.Equal("patch-plan.json", manifestFromDisk!.PatchPlanPath);
        Assert.Equal(2, manifestFromDisk.PatchPlanEntryCount);
    }

    [Fact]
    public void Generate_WithCamelCaseObjectPlan_ExtractsEntriesArray()
    {
        using var temp = new TempDirectory("plan-object");
        ModsRootFixture fixture = BakingTestData.CreateModsRoot(temp);
        string planPath = temp.CreateFile("input/patch-plan.json", BakingTestData.CamelCaseObjectPlanJson);
        string output = temp.PathOf("out");

        BakingResult result = BakedCatalogBuilder.Generate(new BakingOptions
        {
            ModRoots = [fixture.ModsRoot],
            OutputDirectory = output,
            SmapiAssemblyPath = BakingTestData.StubSmapiPath,
            PatchPlanPath = planPath,
        });

        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        Assert.Equal(1, result.Manifest!.PatchPlanEntryCount);

        string copiedPlan = File.ReadAllText(result.PatchPlanPath!);
        using JsonDocument document = JsonDocument.Parse(copiedPlan);
        Assert.Equal(JsonValueKind.Array, document.RootElement.ValueKind);
        Assert.Equal(1, document.RootElement.GetArrayLength());
        JsonElement entry = document.RootElement[0];
        Assert.Equal("a.alpha", entry.GetProperty("modId").GetString());
        Assert.Equal("postfix", entry.GetProperty("kind").GetString());
        Assert.Equal("skipped", entry.GetProperty("status").GetString());
        Assert.True(entry.TryGetProperty("targetType", out _), "Unknown Patcher diagnostic fields should be preserved.");
        Assert.DoesNotContain("dynamicCalls", copiedPlan);

        string source = File.ReadAllText(result.CatalogSourcePath!);
        Assert.Contains(""" ""kind"": ""postfix"" """.Trim(), source);
        Assert.DoesNotContain("dynamicCalls", source);
    }

    [Fact]
    public void Generate_WithNumericEnumValues_ValidatesPlan()
    {
        using var temp = new TempDirectory("plan-numeric");
        ModsRootFixture fixture = BakingTestData.CreateModsRoot(temp);
        string planPath = temp.CreateFile("plan.json", BakingTestData.NumericEnumPlanJson);

        BakedCatalogGenerationResult result = BakedModCatalogGenerator.Generate(new BakingOptions
        {
            ModRoots = [fixture.ModsRoot],
            SmapiAssemblyPath = BakingTestData.StubSmapiPath,
            PatchPlanPath = planPath,
        });

        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        Assert.Equal(2, result.Manifest!.PatchPlanEntryCount);
        using JsonDocument document = JsonDocument.Parse(result.PatchPlanJson!);
        Assert.Equal(2, document.RootElement.GetArrayLength());
        Assert.Equal(2, document.RootElement[0].GetProperty("kind").GetInt32());
        Assert.Equal("Postfix", document.RootElement[1].GetProperty("kind").GetString());
    }

    [Fact]
    public void Generate_WithEmptyPlanArray_IsValid()
    {
        using var temp = new TempDirectory("plan-empty");
        ModsRootFixture fixture = BakingTestData.CreateModsRoot(temp);
        string planPath = temp.CreateFile("plan.json", "[]");
        string output = temp.PathOf("out");

        BakingResult result = BakedCatalogBuilder.Generate(new BakingOptions
        {
            ModRoots = [fixture.ModsRoot],
            OutputDirectory = output,
            SmapiAssemblyPath = BakingTestData.StubSmapiPath,
            PatchPlanPath = planPath,
        });

        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        Assert.Equal(0, result.Manifest!.PatchPlanEntryCount);
        Assert.Equal("patch-plan.json", result.Manifest.PatchPlanPath);
        Assert.Equal("[]\n", File.ReadAllText(result.PatchPlanPath!));
        Assert.Contains("public string HarmonyPlanJson => @\"[]\";", File.ReadAllText(result.CatalogSourcePath!));
    }

    [Fact]
    public void Generate_WithInvalidEntryKind_FailsAndWritesNoFiles()
    {
        using var temp = new TempDirectory("plan-bad-kind");
        ModsRootFixture fixture = BakingTestData.CreateModsRoot(temp);
        string planPath = temp.CreateFile("plan.json", """[{ "modId": "a.alpha", "target": "X::Y", "kind": "bogus" }]""");
        string output = temp.PathOf("out");

        BakingResult result = BakedCatalogBuilder.Generate(new BakingOptions
        {
            ModRoots = [fixture.ModsRoot],
            OutputDirectory = output,
            SmapiAssemblyPath = BakingTestData.StubSmapiPath,
            PatchPlanPath = planPath,
        });

        Assert.False(result.Success);
        Assert.Contains(result.Diagnostics, diagnostic => diagnostic.Code == "HARMONY_PLAN_INVALID" && diagnostic.Message.Contains("kind"));
        Assert.Empty(result.FilesWritten);
        Assert.False(Directory.Exists(output) && Directory.EnumerateFileSystemEntries(output).Any());
    }

    [Fact]
    public void Generate_WithMalformedJsonPlan_Fails()
    {
        using var temp = new TempDirectory("plan-malformed");
        ModsRootFixture fixture = BakingTestData.CreateModsRoot(temp);
        string planPath = temp.CreateFile("plan.json", "{ not valid json");

        BakedCatalogGenerationResult result = BakedModCatalogGenerator.Generate(new BakingOptions
        {
            ModRoots = [fixture.ModsRoot],
            SmapiAssemblyPath = BakingTestData.StubSmapiPath,
            PatchPlanPath = planPath,
        });

        Assert.False(result.Success);
        Assert.Contains(result.Diagnostics, diagnostic => diagnostic.Code == "HARMONY_PLAN_INVALID");
    }

    [Fact]
    public void Generate_WithObjectPlanWithoutEntries_Fails()
    {
        using var temp = new TempDirectory("plan-no-entries");
        ModsRootFixture fixture = BakingTestData.CreateModsRoot(temp);
        string planPath = temp.CreateFile("plan.json", """{ "patches": [] }""");

        BakedCatalogGenerationResult result = BakedModCatalogGenerator.Generate(new BakingOptions
        {
            ModRoots = [fixture.ModsRoot],
            SmapiAssemblyPath = BakingTestData.StubSmapiPath,
            PatchPlanPath = planPath,
        });

        Assert.False(result.Success);
        Assert.Contains(result.Diagnostics, diagnostic => diagnostic.Code == "HARMONY_PLAN_INVALID");
    }

    [Fact]
    public void Generate_WithMissingPlanFile_Fails()
    {
        using var temp = new TempDirectory("plan-missing");
        ModsRootFixture fixture = BakingTestData.CreateModsRoot(temp);

        BakedCatalogGenerationResult result = BakedModCatalogGenerator.Generate(new BakingOptions
        {
            ModRoots = [fixture.ModsRoot],
            SmapiAssemblyPath = BakingTestData.StubSmapiPath,
            PatchPlanPath = temp.PathOf("nope/patch-plan.json"),
        });

        Assert.False(result.Success);
        Assert.Contains(result.Diagnostics, diagnostic => diagnostic.Code == "HARMONY_PLAN_NOT_FOUND");
    }

    [Fact]
    public void Generate_WithWrongFieldTypesInPlan_Fails()
    {
        using var temp = new TempDirectory("plan-types");
        ModsRootFixture fixture = BakingTestData.CreateModsRoot(temp);
        string planPath = temp.CreateFile(
            "plan.json",
            """[{ "modId": 42, "target": "X::Y", "kind": "prefix", "priority": "high", "before": "z.core" }]""");

        BakedCatalogGenerationResult result = BakedModCatalogGenerator.Generate(new BakingOptions
        {
            ModRoots = [fixture.ModsRoot],
            SmapiAssemblyPath = BakingTestData.StubSmapiPath,
            PatchPlanPath = planPath,
        });

        Assert.False(result.Success);
        int invalidCount = result.Diagnostics.Count(diagnostic => diagnostic.Code == "HARMONY_PLAN_INVALID");
        Assert.True(invalidCount >= 3, $"Expected at least 3 validation errors, got {invalidCount}: {string.Join(" | ", result.Diagnostics)}");
    }
}
