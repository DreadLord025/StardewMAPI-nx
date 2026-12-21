using System.Reflection;
using System.Runtime.Loader;
using StardewModdingAPI;
using StardewModdingAPI.Hosting;
using Xunit;

namespace StardewMAPI.Nx.Baking.Tests;

[Collection(BakedApiProxyRegistryCollection.Name)]
public sealed class CompileAndRunTests
{
    [Fact]
    public async Task BuildAsync_CompilesAgainstStubContract_AndGeneratedCatalogLoads()
    {
        using var temp = new TempDirectory("compile");
        ModsRootFixture fixture = BakingTestData.CreateModsRoot(temp);
        string planPath = temp.CreateFile("input/patch-plan.json", BakingTestData.PascalCaseArrayPlanJson);
        string output = temp.PathOf("out");

        var options = new BakingOptions
        {
            ModRoots = [fixture.ModsRoot],
            OutputDirectory = output,
            SmapiAssemblyPath = BakingTestData.StubSmapiPath,
            PatchPlanPath = planPath,
            Compile = true,
            Configuration = "Release",
            TargetFramework = "net8.0",
            ProjectName = "BakedModsCompileTest",
            CatalogClassName = "FixtureGeneratedCatalog",
            Namespace = "StardewMAPI.Nx.Baking.Tests.Generated",
        };

        BakingResult result = await BakedCatalogBuilder.BuildAsync(options);

        Assert.True(
            result.Success,
            string.Join("\n", result.Diagnostics) + "\n--- compile output ---\n" + (result.Compile?.Output ?? "<none>"));
        Assert.NotNull(result.Compile);
        Assert.True(result.Compile!.Success, result.Compile.Output);
        Assert.Equal(0, result.Compile.ExitCode);
        Assert.NotNull(result.Compile.AssemblyPath);
        Assert.True(File.Exists(result.Compile.AssemblyPath));
        Assert.Equal(8, result.FilesWritten.Count);
        Assert.NotNull(result.ProjectPath);
        Assert.EndsWith("BakedModsCompileTest.csproj", result.ProjectPath, StringComparison.Ordinal);
        Assert.DoesNotContain(result.Diagnostics, diagnostic => diagnostic.Severity == BakingSeverity.Error);

        string projectXml = File.ReadAllText(result.ProjectPath!);
        Assert.Contains("<TargetFramework>net8.0</TargetFramework>", projectXml);
        Assert.Contains("<Compile Include=\"BakedModCatalog.g.cs\" />", projectXml);
        Assert.Contains("<EnableDefaultCompileItems>false</EnableDefaultCompileItems>", projectXml);
        Assert.Contains("<TreatWarningsAsErrors>true</TreatWarningsAsErrors>", projectXml);
        Assert.Contains("<Reference Include=\"StardewModdingAPI\">", projectXml);
        Assert.Contains("<Reference Include=\"FixtureModAlpha\">", projectXml);
        Assert.Contains("<Reference Include=\"FixtureModZulu\">", projectXml);
        Assert.DoesNotContain("<Reference Include=\"FixtureModNoEntry\">", projectXml);
        Assert.Equal(3, CountOccurrences(projectXml, "<Private>false</Private>"));

        BakedCatalogManifest? manifestFromDisk = BakingJson.DeserializeManifest(File.ReadAllText(result.ManifestPath!));
        Assert.NotNull(manifestFromDisk);
        Assert.Equal(3, manifestFromDisk!.Mods.Count);

        Assembly assembly = AssemblyLoadContext.Default.LoadFromAssemblyPath(result.Compile.AssemblyPath!);
        Type? catalogType = assembly.GetType("StardewMAPI.Nx.Baking.Tests.Generated.FixtureGeneratedCatalog");
        Assert.NotNull(catalogType);
        object? instance = Activator.CreateInstance(catalogType!);
        Assert.NotNull(instance);

        var catalog = Assert.IsAssignableFrom<IBakedModCatalog>(instance);
        Assert.Equal(3, catalog.Mods.Count);
        Assert.Equal(["z.core", "a.alpha", "b.pack"], catalog.Mods.Select(entry => entry.UniqueId).ToArray());

        BakedModEntry alpha = catalog.Mods.Single(entry => entry.UniqueId == "a.alpha");
        Assert.False(alpha.IsContentPack);
        Assert.Equal("/switch/StardewMAPI-nx/Mods/Alpha Mod", alpha.DirectoryPath);
        Assert.NotNull(alpha.ModType);
        Assert.Equal("FixtureModAlpha.ModEntry", alpha.ModType!.FullName);
        Assert.Equal("FixtureModAlpha", alpha.ModType.Assembly.GetName().Name);
        Assert.Equal("Alpha dependent mod", alpha.Manifest.Description);
        Assert.Equal("1.4.0", alpha.Manifest.Version.ToString());
        Assert.Equal("a.alpha", alpha.Manifest.UniqueID);
        Assert.Equal("FixtureModAlpha.dll", alpha.Manifest.EntryDll);
        Assert.Null(alpha.Manifest.ContentPackFor);
        IManifestDependency alphaDependency = Assert.Single(alpha.Manifest.Dependencies);
        Assert.Equal("z.core", alphaDependency.UniqueID);
        Assert.Equal("2.0.0", alphaDependency.MinimumVersion!.ToString());
        Assert.True(alphaDependency.IsRequired);

        BakedModEntry pack = catalog.Mods.Single(entry => entry.UniqueId == "b.pack");
        Assert.True(pack.IsContentPack);
        Assert.Null(pack.ModType);
        Assert.Equal("/switch/StardewMAPI-nx/Mods/Pack", pack.DirectoryPath);
        Assert.Null(pack.Manifest.EntryDll);
        Assert.NotNull(pack.Manifest.ContentPackFor);
        Assert.Equal("z.core", pack.Manifest.ContentPackFor!.UniqueID);
        Assert.Equal("2.0.0", pack.Manifest.ContentPackFor.MinimumVersion!.ToString());
        IManifestDependency packDependency = Assert.Single(pack.Manifest.Dependencies);
        Assert.Equal("a.alpha", packDependency.UniqueID);
        Assert.False(packDependency.IsRequired);
        Assert.Null(packDependency.MinimumVersion);

        BakedModEntry zulu = catalog.Mods.Single(entry => entry.UniqueId == "z.core");
        Assert.Equal("FixtureModZulu.ModEntry", zulu.ModType!.FullName);
        Assert.Equal("FixtureModZulu", zulu.ModType.Assembly.GetName().Name);
        Assert.Equal("Zulu core mod", zulu.Manifest.Description);
        Assert.Equal(["Nexus:1234"], zulu.Manifest.UpdateKeys);
        Assert.Equal("2.1.0", zulu.Manifest.Version.ToString());

        var harmonyProvider = Assert.IsAssignableFrom<IBakedHarmonyPlanProvider>(instance);
        Assert.Contains("StardewValley.Game1::Update", harmonyProvider.HarmonyPlanJson);
        Assert.StartsWith("[", harmonyProvider.HarmonyPlanJson.TrimStart());

        var proxyProvider = Assert.IsAssignableFrom<IBakedProxyProvider>(instance);
        BakedApiProxyRegistry.Clear();
        proxyProvider.RegisterInterfaceProxies();
        Assert.Equal(0, BakedApiProxyRegistry.Count);
    }

    [Fact]
    public async Task BuildAsync_CompileFailure_ReturnsFailedResultWithDiagnostic()
    {
        using var temp = new TempDirectory("compile-fail");
        ModsRootFixture fixture = BakingTestData.CreateModsRoot(temp);
        string output = temp.PathOf("out");

        BakingResult result = await BakedCatalogBuilder.BuildAsync(new BakingOptions
        {
            ModRoots = [fixture.ModsRoot],
            OutputDirectory = output,
            SmapiAssemblyPath = BakingTestData.StubSmapiPath,
            Compile = true,
            TargetFramework = "net99.0",
            ProjectName = "BakedModsBrokenTfm",
        });

        Assert.False(result.Success);
        Assert.NotNull(result.Compile);
        Assert.False(result.Compile!.Success);
        Assert.NotEqual(0, result.Compile.ExitCode);
        Assert.Null(result.Compile.AssemblyPath);
        Assert.NotEmpty(result.Compile.Output);
        Assert.Contains(result.Diagnostics, diagnostic => diagnostic.Code == "COMPILE_FAILED" && diagnostic.Severity == BakingSeverity.Error);
        Assert.Equal(7, result.FilesWritten.Count);
        Assert.True(File.Exists(result.CatalogSourcePath));
        Assert.True(File.Exists(result.ProjectPath));
        Assert.True(File.Exists(result.ManifestPath));
    }

    [Fact]
    public void GetExpectedAssemblyPath_UsesStandardBinLayout()
    {
        using var temp = new TempDirectory("expected-path");
        string projectPath = temp.PathOf("out/BakedMods.csproj");

        string expected = BakedCatalogProjectBuilder.GetExpectedAssemblyPath(projectPath, "net8.0", "BakedMods", "Release");

        Assert.Equal(temp.PathOf("out/bin/Release/net8.0/BakedMods.dll"), expected);
    }

    private static int CountOccurrences(string text, string value)
    {
        int count = 0;
        int index = 0;
        while ((index = text.IndexOf(value, index, StringComparison.Ordinal)) >= 0)
        {
            count++;
            index += value.Length;
        }

        return count;
    }
}
