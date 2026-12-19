using Xunit;

namespace StardewMAPI.Nx.Baking.Tests;

public sealed class DeterminismTests
{
    [Fact]
    public void Generate_SameInputs_ProducesIdenticalSourceAndManifest()
    {
        using var temp = new TempDirectory("determinism");
        ModsRootFixture fixture = BakingTestData.CreateModsRoot(temp);
        var options = new BakingOptions
        {
            ModRoots = [fixture.ModsRoot],
            SmapiAssemblyPath = BakingTestData.StubSmapiPath,
        };

        BakedCatalogGenerationResult first = BakedModCatalogGenerator.Generate(options);
        BakedCatalogGenerationResult second = BakedModCatalogGenerator.Generate(options);

        Assert.True(first.Success, string.Join("\n", first.Diagnostics));
        Assert.True(second.Success, string.Join("\n", second.Diagnostics));
        Assert.Equal(first.Source, second.Source);
        Assert.Equal(BakingJson.SerializeManifest(first.Manifest!), BakingJson.SerializeManifest(second.Manifest!));
    }

    [Fact]
    public void Generate_ClonedModsRoot_ProducesIdenticalSourceIndependentOfBuildPath()
    {
        using var tempA = new TempDirectory("determinism-a");
        using var tempB = new TempDirectory("determinism-b");
        ModsRootFixture fixtureA = BakingTestData.CreateModsRoot(tempA, "mods");
        ModsRootFixture fixtureB = BakingTestData.CreateModsRoot(tempB, "mods");

        BakedCatalogGenerationResult first = BakedModCatalogGenerator.Generate(new BakingOptions
        {
            ModRoots = [fixtureA.ModsRoot],
            SmapiAssemblyPath = BakingTestData.StubSmapiPath,
        });
        BakedCatalogGenerationResult second = BakedModCatalogGenerator.Generate(new BakingOptions
        {
            ModRoots = [fixtureB.ModsRoot],
            SmapiAssemblyPath = BakingTestData.StubSmapiPath,
        });

        Assert.True(first.Success, string.Join("\n", first.Diagnostics));
        Assert.True(second.Success, string.Join("\n", second.Diagnostics));
        Assert.Equal(first.Source, second.Source);
        Assert.DoesNotContain(tempA.Root, first.Source);
        Assert.DoesNotContain(tempA.Root.Replace("\\", "\\\\", StringComparison.Ordinal), first.Source);

        // The manifest records the build-time source directories, which differ between the two temp roots,
        // while host directories and hashes match.
        Assert.Equal(
            first.Manifest!.Mods.Select(mod => mod.HostDirectory),
            second.Manifest!.Mods.Select(mod => mod.HostDirectory));
        Assert.Equal(
            first.Manifest.Mods.Select(mod => mod.Hash),
            second.Manifest.Mods.Select(mod => mod.Hash));
        Assert.NotEqual(first.Manifest.Mods[0].Directory, second.Manifest.Mods[0].Directory);
    }

    [Fact]
    public void Generate_RepeatedOutputWrites_AreByteIdentical()
    {
        using var temp = new TempDirectory("determinism-write");
        ModsRootFixture fixture = BakingTestData.CreateModsRoot(temp);
        string outputA = temp.PathOf("out-a");
        string outputB = temp.PathOf("out-b");
        var options = new BakingOptions
        {
            ModRoots = [fixture.ModsRoot],
            SmapiAssemblyPath = BakingTestData.StubSmapiPath,
            OutputDirectory = outputA,
        };

        BakingResult first = BakedCatalogBuilder.Generate(options);
        BakingResult second = BakedCatalogBuilder.Generate(options with { OutputDirectory = outputB });

        Assert.True(first.Success, string.Join("\n", first.Diagnostics));
        Assert.True(second.Success, string.Join("\n", second.Diagnostics));
        Assert.Equal(File.ReadAllText(first.CatalogSourcePath!), File.ReadAllText(second.CatalogSourcePath!));
        Assert.Equal(File.ReadAllText(first.ProjectPath!), File.ReadAllText(second.ProjectPath!));
        Assert.Equal(File.ReadAllText(first.ManifestPath!), File.ReadAllText(second.ManifestPath!));
        Assert.Equal(
            [Path.GetFileName(first.CatalogSourcePath!), Path.GetFileName(first.ProjectPath!), Path.GetFileName(first.ManifestPath!)],
            [Path.GetFileName(second.CatalogSourcePath!), Path.GetFileName(second.ProjectPath!), Path.GetFileName(second.ManifestPath!)]);
    }
}
