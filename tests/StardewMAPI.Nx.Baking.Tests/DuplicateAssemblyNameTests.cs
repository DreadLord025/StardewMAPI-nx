using StardewMAPI.Nx.Baking;
using Xunit;

namespace StardewMAPI.Nx.Baking.Tests;

public sealed class DuplicateAssemblyNameTests
{
    [Fact]
    public void Generate_TwoModsWithSameEntryAssemblyName_FailsWithDuplicateAssemblyNameDiagnostic()
    {
        using var temp = new TempDirectory("dup-assembly");
        string rootA = BakingTestData.CreateSingleModRoot(temp, "dup.a", "FixtureModAlpha.dll", relativeRoot: "rootA");
        string rootB = BakingTestData.CreateSingleModRoot(temp, "dup.b", "FixtureModAlpha.dll", relativeRoot: "rootB");
        string output = temp.PathOf("out");

        BakingResult result = BakedCatalogBuilder.Generate(new BakingOptions
        {
            ModRoots = [rootA, rootB],
            OutputDirectory = output,
            SmapiAssemblyPath = BakingTestData.StubSmapiPath,
        });

        Assert.False(result.Success);
        BakingDiagnostic diagnostic = Assert.Single(result.Diagnostics, d => d.Code == "DUPLICATE_ASSEMBLY_NAME");
        Assert.Equal(BakingSeverity.Error, diagnostic.Severity);
        Assert.Contains("FixtureModAlpha", diagnostic.Message, StringComparison.Ordinal);
        Assert.Contains("dup.b", diagnostic.Message, StringComparison.Ordinal);
        Assert.Contains("dup.a", diagnostic.Message, StringComparison.Ordinal);
        Assert.False(Directory.Exists(output));
    }

    [Fact]
    public void Generate_SingleModWithEntryAssembly_StillBakes()
    {
        using var temp = new TempDirectory("dup-assembly-control");
        string root = BakingTestData.CreateSingleModRoot(temp, "single.mod", "FixtureModAlpha.dll", relativeRoot: "root");
        string output = temp.PathOf("out");

        BakingResult result = BakedCatalogBuilder.Generate(new BakingOptions
        {
            ModRoots = [root],
            OutputDirectory = output,
            SmapiAssemblyPath = BakingTestData.StubSmapiPath,
        });

        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        Assert.DoesNotContain(result.Diagnostics, d => d.Code == "DUPLICATE_ASSEMBLY_NAME");
        Assert.Single(result.Manifest!.Mods);
    }
}
