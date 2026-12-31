using System.Reflection;
using System.Runtime.Loader;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using FixtureConsumerMod;
using StardewMAPI.Nx.Proxies;
using StardewModdingAPI;
using StardewModdingAPI.Framework.Reflection;
using StardewModdingAPI.Hosting;
using Xunit;

namespace StardewMAPI.Nx.Baking.Tests;

[Collection(BakedApiProxyRegistryCollection.Name)]
public sealed class ApiProxyTests : IDisposable
{
    private static readonly Lazy<Task<CompiledConsumerCatalog>> CompiledConsumer =
        new(CompileConsumerCatalogAsync, LazyThreadSafetyMode.ExecutionAndPublication);

    public void Dispose()
    {
        BakedApiProxyRegistry.Clear();
    }

    private static void CopyFixture(TempDirectory temp, string relativeDirectory, string fixtureDll)
    {
        string directory = temp.CreateDirectory(relativeDirectory);
        File.Copy(BakingTestData.FixtureAssemblyPath(fixtureDll), Path.Combine(directory, fixtureDll), overwrite: true);
    }

    [Fact]
    public void Generate_ConsumerMod_GeneratesProxyFilesManifestAndCatalogDelegation()
    {
        using var temp = new TempDirectory("proxy-generate");
        string modsRoot = BakingTestData.CreateSingleModRoot(temp, "fixture.consumer", "FixtureModConsumer.dll");
        string output = temp.PathOf("out");

        BakingResult result = BakedCatalogBuilder.Generate(new BakingOptions
        {
            ModRoots = [modsRoot],
            OutputDirectory = output,
            SmapiAssemblyPath = BakingTestData.StubSmapiPath,
        });

        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        Assert.DoesNotContain(result.Diagnostics, diagnostic => diagnostic.Severity == BakingSeverity.Error);
        Assert.Equal(
            ["BakedModCatalog.g.cs", "GeneratedApiProxies.g.cs", "api-proxies.json", "BakedModBootstrap.g.cs", "SwitchHostPaths.cs", "SwitchPlatformHost.cs", "SwitchHostBootstrap.cs", "BakedMods.csproj", "baked-catalog.json"],
            result.FilesWritten.Select(path => Path.GetFileName(path)!).ToArray());
        Assert.NotNull(result.ApiProxySourcePath);
        Assert.NotNull(result.ApiProxyReportPath);
        Assert.True(File.Exists(result.ApiProxySourcePath));
        Assert.True(File.Exists(result.ApiProxyReportPath));

        string proxySource = File.ReadAllText(result.ApiProxySourcePath!);
        Assert.Contains("namespace StardewMAPI.Nx.Baked;", proxySource);
        Assert.Contains("public sealed class GeneratedApiProxyRegistry : global::StardewModdingAPI.Hosting.IBakedProxyProvider", proxySource);
        Assert.Contains("GeneratedApiProxy_FixtureModConsumer_FixtureConsumerMod_IGenericModConfigMenuApi", proxySource);
        Assert.Contains("global::FixtureConsumerMod.IGenericModConfigMenuApi", proxySource);

        string catalogSource = File.ReadAllText(result.CatalogSourcePath!);
        Assert.Contains("new global::StardewMAPI.Nx.Baked.GeneratedApiProxyRegistry().RegisterInterfaceProxies();", catalogSource);
        Assert.DoesNotContain("// No interface proxies were registered by the baker.", catalogSource);

        string projectXml = File.ReadAllText(result.ProjectPath!);
        Assert.Contains("<Compile Include=\"BakedModCatalog.g.cs\" />", projectXml);
        Assert.Contains("<Compile Include=\"GeneratedApiProxies.g.cs\" />", projectXml);
        Assert.Contains("<Reference Include=\"StardewModdingAPI\">", projectXml);
        Assert.Contains("<Reference Include=\"FixtureModConsumer\">", projectXml);
        Assert.Equal(2, CountOccurrences(projectXml, "<Private>false</Private>"));

        BakedCatalogManifest? manifest = BakingJson.DeserializeManifest(File.ReadAllText(result.ManifestPath!));
        Assert.NotNull(manifest);
        Assert.Equal(
            ["BakedModCatalog.g.cs", "GeneratedApiProxies.g.cs", "api-proxies.json", "BakedModBootstrap.g.cs", "SwitchHostPaths.cs", "SwitchPlatformHost.cs", "SwitchHostBootstrap.cs", "BakedMods.csproj", "baked-catalog.json"],
            manifest!.GeneratedFiles);

        BakedCatalogApiProxySummary proxies = Assert.IsType<BakedCatalogApiProxySummary>(manifest.ApiProxies);
        Assert.Equal("GeneratedApiProxies.g.cs", proxies.SourceFile);
        Assert.Equal("api-proxies.json", proxies.ReportFile);
        Assert.Equal("StardewMAPI.Nx.Baked", proxies.Namespace);
        Assert.Equal("GeneratedApiProxyRegistry", proxies.RegistryClass);
        Assert.Equal(1, proxies.RequestCount);
        Assert.Equal(ComputeSha256(proxySource), proxies.SourceHash);
        Assert.Matches("^[0-9a-f]{64}$", proxies.SourceHash);

        BakedCatalogApiProxyRecord proxy = Assert.Single(proxies.Interfaces);
        Assert.Equal("FixtureConsumerMod.IGenericModConfigMenuApi", proxy.Interface);
        Assert.Equal("global::FixtureConsumerMod.IGenericModConfigMenuApi", proxy.InterfaceType);
        Assert.Equal("StardewMAPI.Nx.Baked.GeneratedApiProxy_FixtureModConsumer_FixtureConsumerMod_IGenericModConfigMenuApi", proxy.ProxyType);
        Assert.Equal("FixtureModConsumer", proxy.DeclaringAssembly);
        Assert.Equal(["FixtureModConsumer"], proxy.RequestedBy);
        Assert.Equal(["spacechase0.GenericModConfigMenu"], proxy.RequestedUniqueIds);
        Assert.Equal(3, proxy.MemberCount);

        using JsonDocument report = JsonDocument.Parse(File.ReadAllText(result.ApiProxyReportPath!));
        JsonElement root = report.RootElement;
        Assert.True(root.GetProperty("success").GetBoolean());
        Assert.Equal(1, root.GetProperty("report").GetProperty("requests").GetArrayLength());
        Assert.Equal(1, root.GetProperty("plan").GetProperty("interfaces").GetArrayLength());
        Assert.Equal(result.ApiProxySourcePath, root.GetProperty("sourcePath").GetString());
    }

    [Fact]
    public void Generate_ConsumerMod_WithApiProxiesDisabled_KeepsCatalogOnlyOutput()
    {
        using var temp = new TempDirectory("proxy-off");
        string modsRoot = BakingTestData.CreateSingleModRoot(temp, "fixture.consumer", "FixtureModConsumer.dll");
        string output = temp.PathOf("out");

        BakingResult result = BakedCatalogBuilder.Generate(new BakingOptions
        {
            ModRoots = [modsRoot],
            OutputDirectory = output,
            SmapiAssemblyPath = BakingTestData.StubSmapiPath,
            EnableApiProxies = false,
        });

        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        Assert.Equal(
            ["BakedModCatalog.g.cs", "BakedModBootstrap.g.cs", "SwitchHostPaths.cs", "SwitchPlatformHost.cs", "SwitchHostBootstrap.cs", "BakedMods.csproj", "baked-catalog.json"],
            result.FilesWritten.Select(path => Path.GetFileName(path)!).ToArray());
        Assert.Null(result.ApiProxySourcePath);
        Assert.Null(result.ApiProxyReportPath);
        Assert.False(File.Exists(Path.Combine(output, "GeneratedApiProxies.g.cs")));
        Assert.False(File.Exists(Path.Combine(output, "api-proxies.json")));
        Assert.Null(result.Manifest!.ApiProxies);
        Assert.DoesNotContain("\"apiProxies\"", File.ReadAllText(result.ManifestPath!));

        string catalogSource = File.ReadAllText(result.CatalogSourcePath!);
        Assert.Contains("// No interface proxies were registered by the baker.", catalogSource);
        Assert.DoesNotContain("GeneratedApiProxyRegistry", catalogSource);
        Assert.DoesNotContain("GeneratedApiProxies.g.cs", File.ReadAllText(result.ProjectPath!));
    }

    [Fact]
    public void Generate_ConsumerMod_WithoutSmapiReference_WarnsAndSkipsProxies()
    {
        using var temp = new TempDirectory("proxy-no-smapi");
        string modsRoot = BakingTestData.CreateSingleModRoot(temp, "fixture.consumer", "FixtureModConsumer.dll");

        BakedCatalogGenerationResult result = BakedModCatalogGenerator.Generate(new BakingOptions
        {
            ModRoots = [modsRoot],
            OutputDirectory = temp.PathOf("out"),
        });

        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        Assert.Contains(result.Diagnostics, diagnostic => diagnostic.Code == "API_PROXIES_SMAPI_REQUIRED" && diagnostic.Severity == BakingSeverity.Warning);
        Assert.Contains(result.Diagnostics, diagnostic => diagnostic.Code == "SMAPI_REFERENCE_OMITTED");
        Assert.Null(result.ApiProxySource);
        Assert.Null(result.ApiProxyGeneration);
        Assert.Null(result.Manifest!.ApiProxies);
        Assert.Contains("// No interface proxies were registered by the baker.", result.Source);
    }

    [Fact]
    public void Generate_WithInvalidProxySearchDirectory_WarnsAndContinues()
    {
        using var temp = new TempDirectory("proxy-search-warning");
        string modsRoot = BakingTestData.CreateSingleModRoot(temp, "fixture.consumer", "FixtureModConsumer.dll");

        BakedCatalogGenerationResult result = BakedModCatalogGenerator.Generate(new BakingOptions
        {
            ModRoots = [modsRoot],
            OutputDirectory = temp.PathOf("out"),
            SmapiAssemblyPath = BakingTestData.StubSmapiPath,
            ProxySearchDirectories = [temp.PathOf("does-not-exist")],
        });

        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        Assert.Contains(result.Diagnostics, diagnostic => diagnostic.Code == "API_PROXY_SEARCH_DIRECTORY_NOT_FOUND" && diagnostic.Severity == BakingSeverity.Warning);
        Assert.NotNull(result.ApiProxySource);
        Assert.NotNull(result.Manifest!.ApiProxies);
    }

    [Fact]
    public void Generate_SharedContractMod_WithoutSearchDirectory_FailsWithInterfaceNotResolved()
    {
        using var temp = new TempDirectory("proxy-contract-missing");
        string modsRoot = BakingTestData.CreateSingleModRoot(temp, "fixture.shared", "FixtureModSharedConsumer.dll");
        string smapiPath = CopyStubSmapiToIsolatedDirectory(temp);
        string output = temp.PathOf("out");

        BakingResult result = BakedCatalogBuilder.Generate(new BakingOptions
        {
            ModRoots = [modsRoot],
            OutputDirectory = output,
            SmapiAssemblyPath = smapiPath,
        });

        Assert.False(result.Success);
        Assert.Empty(result.FilesWritten);
        BakingDiagnostic diagnostic = Assert.Single(result.Diagnostics, item => item.Code == "API_PROXY_INTERFACE_NOT_RESOLVED");
        Assert.Equal(BakingSeverity.Error, diagnostic.Severity);
        Assert.Equal("fixture.shared", diagnostic.ModId);
        Assert.Contains("FixtureContracts.ISharedContractApi", diagnostic.Message);
        Assert.Contains("--search-dir", diagnostic.Message);
    }

    [Fact]
    public async Task Generate_SharedContractMod_WithSearchDirectory_GeneratesProxyReferenceAndCompiles()
    {
        using var temp = new TempDirectory("proxy-contract-search");
        string modsRoot = BakingTestData.CreateSingleModRoot(temp, "fixture.shared", "FixtureModSharedConsumer.dll");
        string smapiPath = CopyStubSmapiToIsolatedDirectory(temp);
        string searchDirectory = AppContext.BaseDirectory;
        string output = temp.PathOf("out");

        BakingResult result = await BakedCatalogBuilder.BuildAsync(new BakingOptions
        {
            ModRoots = [modsRoot],
            OutputDirectory = output,
            SmapiAssemblyPath = smapiPath,
            ProxySearchDirectories = [searchDirectory],
            Compile = true,
            Configuration = "Release",
            TargetFramework = "net8.0",
            ProjectName = "BakedModsSharedProxyCompile",
        });

        Assert.True(
            result.Success,
            string.Join("\n", result.Diagnostics) + "\n--- compile output ---\n" + (result.Compile?.Output ?? "<none>"));
        Assert.NotNull(result.Compile);
        Assert.True(result.Compile!.Success, result.Compile.Output);
        Assert.Equal(0, result.Compile.ExitCode);
        Assert.NotNull(result.Compile.AssemblyPath);
        Assert.True(File.Exists(result.Compile.AssemblyPath));
        Assert.DoesNotMatch(@"\bwarning\s+[A-Za-z]{1,3}\d+", result.Compile.Output);

        BakedCatalogApiProxySummary proxies = Assert.IsType<BakedCatalogApiProxySummary>(result.Manifest!.ApiProxies);
        BakedCatalogApiProxyRecord proxy = Assert.Single(proxies.Interfaces);
        Assert.Equal("FixtureContracts.ISharedContractApi", proxy.Interface);
        Assert.Equal("FixtureContracts", proxy.DeclaringAssembly);
        Assert.Equal("StardewMAPI.Nx.Baked.GeneratedApiProxy_FixtureContracts_ISharedContractApi", proxy.ProxyType);
        Assert.Equal(["fixture.shared"], proxy.RequestedUniqueIds);
        Assert.Equal(2, proxy.MemberCount);

        string proxySource = File.ReadAllText(result.ApiProxySourcePath!);
        Assert.Contains("public sealed class GeneratedApiProxy_FixtureContracts_ISharedContractApi : global::FixtureContracts.ISharedContractApi", proxySource);

        string projectXml = File.ReadAllText(result.ProjectPath!);
        string contractsPath = Path.Combine(searchDirectory, "FixtureContracts.dll");
        Assert.Contains("<Reference Include=\"FixtureContracts\">", projectXml);
        Assert.Contains($"<HintPath>{contractsPath}</HintPath>", projectXml);
    }

    [Fact]
    public void Generate_GameConsumer_WithoutGameDirectory_StrictFails_LenientSkipsOnlyThatInterface()
    {
        using var temp = new TempDirectory("proxy-game-missing");
        string modsRoot = temp.CreateDirectory("mods");
        CopyFixture(temp, "mods/GameMenu", "FixtureModGameConsumer.dll");
        temp.CreateFile("mods/GameMenu/manifest.json", BakingTestData.SourceManifest("fixture.gamemenu", entryDll: "FixtureModGameConsumer.dll"));

        var strict = BakedModCatalogGenerator.Generate(new BakingOptions
        {
            ModRoots = [modsRoot],
            OutputDirectory = temp.PathOf("out-strict"),
            SmapiAssemblyPath = BakingTestData.StubSmapiPath,
        });

        Assert.False(strict.Success);
        BakingDiagnostic strictDiagnostic = Assert.Single(strict.Diagnostics, item => item.Code == "API_PROXY_GAME_REFERENCES_MISSING");
        Assert.Equal(BakingSeverity.Error, strictDiagnostic.Severity);
        Assert.Contains("Stardew Valley.dll", strictDiagnostic.Message);

        // Mixed pack: a healthy GMCM proxy must survive in lenient mode when another interface needs game refs.
        temp.CreateDirectory("mods/Consumer");
        CopyFixture(temp, "mods/Consumer", "FixtureModConsumer.dll");
        temp.CreateFile("mods/Consumer/manifest.json", BakingTestData.SourceManifest("fixture.consumer", entryDll: "FixtureModConsumer.dll"));

        BakedCatalogGenerationResult lenient = BakedModCatalogGenerator.Generate(new BakingOptions
        {
            ModRoots = [modsRoot],
            OutputDirectory = temp.PathOf("out"),
            SmapiAssemblyPath = BakingTestData.StubSmapiPath,
            SkipInvalidMods = true,
        });

        Assert.True(lenient.Success, string.Join("\n", lenient.Diagnostics));
        Assert.Contains(lenient.Diagnostics, diagnostic => diagnostic.Code == "API_PROXY_GAME_REFERENCES_MISSING" && diagnostic.Severity == BakingSeverity.Warning);
        Assert.NotNull(lenient.ApiProxySource);
        Assert.Contains("IGenericModConfigMenuApi", lenient.ApiProxySource);
        Assert.DoesNotContain("FixtureModGameConsumer", lenient.ApiProxySource);
        Assert.NotNull(lenient.Manifest!.ApiProxies);
        BakedCatalogApiProxyRecord proxy = Assert.Single(lenient.Manifest.ApiProxies.Interfaces);
        Assert.Equal("FixtureConsumerMod.IGenericModConfigMenuApi", proxy.Interface);
    }

    [Fact]
    public void Generate_GameConsumer_WithCompileAndMissingGameReferences_Fails()
    {
        using var temp = new TempDirectory("proxy-game-compile-missing");
        string modsRoot = BakingTestData.CreateSingleModRoot(temp, "fixture.gamemenu", "FixtureModGameConsumer.dll");

        BakedCatalogGenerationResult result = BakedModCatalogGenerator.Generate(new BakingOptions
        {
            ModRoots = [modsRoot],
            OutputDirectory = temp.PathOf("out"),
            SmapiAssemblyPath = BakingTestData.StubSmapiPath,
            Compile = true,
        });

        Assert.False(result.Success);
        BakingDiagnostic diagnostic = Assert.Single(result.Diagnostics, item => item.Code == "API_PROXY_GAME_REFERENCES_MISSING");
        Assert.Equal(BakingSeverity.Error, diagnostic.Severity);
        Assert.Contains("Stardew Valley.dll", diagnostic.Message);
        Assert.Contains("MonoGame.Framework.dll", diagnostic.Message);
        Assert.Null(result.Source);
        Assert.Null(result.Manifest);
    }

    [Fact]
    public void Generate_GameConsumer_WithGameDirectory_AddsGameReferencesAndMonoGameOverride()
    {
        using var temp = new TempDirectory("proxy-game-refs");
        string modsRoot = BakingTestData.CreateSingleModRoot(temp, "fixture.gamemenu", "FixtureModGameConsumer.dll");
        string gameDirectory = temp.CreateDirectory("game");
        string fakeAssembly = BakingTestData.FixtureAssemblyPath("FixtureContracts.dll");
        foreach (string fileName in new[] { "Stardew Valley.dll", "StardewValley.GameData.dll", "MonoGame.Framework.dll", "xTile.dll", "BmFont.dll" })
            File.Copy(fakeAssembly, Path.Combine(gameDirectory, fileName), overwrite: true);

        var options = new BakingOptions
        {
            ModRoots = [modsRoot],
            OutputDirectory = temp.PathOf("out-a"),
            SmapiAssemblyPath = BakingTestData.StubSmapiPath,
            GameDirectory = gameDirectory,
        };
        BakedCatalogGenerationResult first = BakedModCatalogGenerator.Generate(options);

        Assert.True(first.Success, string.Join("\n", first.Diagnostics));
        Assert.NotNull(first.ApiProxySource);
        Assert.NotNull(first.Manifest!.ApiProxies);
        Assert.DoesNotContain(first.Diagnostics, diagnostic => diagnostic.Code == "API_PROXY_GAME_REFERENCES_MISSING");

        string project = BakedCatalogProjectBuilder.RenderProject(options, first);
        Assert.Contains("<Reference Include=\"Stardew Valley\">", project);
        Assert.Contains("<Reference Include=\"StardewValley.GameData\">", project);
        Assert.Contains("<Reference Include=\"MonoGame.Framework\">", project);
        Assert.Contains("<Reference Include=\"xTile\">", project);
        Assert.Contains("<Reference Include=\"BmFont\">", project);
        Assert.Contains($"<HintPath>{Path.Combine(gameDirectory, "MonoGame.Framework.dll")}</HintPath>", project);

        string overrideDirectory = temp.CreateDirectory("monogame-override");
        string overridePath = Path.Combine(overrideDirectory, "MonoGame.Framework.dll");
        File.Copy(fakeAssembly, overridePath, overwrite: true);
        var overrideOptions = options with
        {
            OutputDirectory = temp.PathOf("out-b"),
            MonoGameAssemblyPath = overridePath,
        };
        BakedCatalogGenerationResult second = BakedModCatalogGenerator.Generate(overrideOptions);

        Assert.True(second.Success, string.Join("\n", second.Diagnostics));
        string overrideProject = BakedCatalogProjectBuilder.RenderProject(overrideOptions, second);
        Assert.Contains($"<HintPath>{overridePath}</HintPath>", overrideProject);
        Assert.Equal(1, CountOccurrences(overrideProject, "<Reference Include=\"MonoGame.Framework\">"));
        Assert.DoesNotContain($"<HintPath>{Path.Combine(gameDirectory, "MonoGame.Framework.dll")}</HintPath>", overrideProject);
    }

    [Fact]
    public void Generate_ConsumerMod_ProxySourceAndManifestHashAreDeterministic()
    {
        using var tempA = new TempDirectory("proxy-determinism-a");
        using var tempB = new TempDirectory("proxy-determinism-b");
        string modsA = BakingTestData.CreateSingleModRoot(tempA, "fixture.consumer", "FixtureModConsumer.dll");
        string modsB = BakingTestData.CreateSingleModRoot(tempB, "fixture.consumer", "FixtureModConsumer.dll");
        var options = new BakingOptions
        {
            ModRoots = [modsA],
            OutputDirectory = tempA.PathOf("out"),
            SmapiAssemblyPath = BakingTestData.StubSmapiPath,
        };

        BakedCatalogGenerationResult first = BakedModCatalogGenerator.Generate(options);
        BakedCatalogGenerationResult second = BakedModCatalogGenerator.Generate(options);
        BakedCatalogGenerationResult cloned = BakedModCatalogGenerator.Generate(options with
        {
            ModRoots = [modsB],
            OutputDirectory = tempB.PathOf("out"),
        });

        Assert.True(first.Success, string.Join("\n", first.Diagnostics));
        Assert.True(second.Success, string.Join("\n", second.Diagnostics));
        Assert.True(cloned.Success, string.Join("\n", cloned.Diagnostics));
        Assert.NotNull(first.ApiProxySource);
        Assert.Equal(first.ApiProxySource, second.ApiProxySource);
        Assert.Equal(first.ApiProxySource, cloned.ApiProxySource);
        Assert.DoesNotContain(tempA.Root, first.ApiProxySource!);
        Assert.DoesNotContain(tempB.Root, cloned.ApiProxySource!);
        Assert.Equal(BakingJson.SerializeManifest(first.Manifest!), BakingJson.SerializeManifest(second.Manifest!));
        Assert.Equal(first.Manifest!.ApiProxies!.SourceHash, cloned.Manifest!.ApiProxies!.SourceHash);
        BakedCatalogApiProxyRecord firstProxy = Assert.Single(first.Manifest.ApiProxies.Interfaces);
        BakedCatalogApiProxyRecord clonedProxy = Assert.Single(cloned.Manifest.ApiProxies.Interfaces);
        Assert.Equal(firstProxy.Interface, clonedProxy.Interface);
        Assert.Equal(firstProxy.ProxyType, clonedProxy.ProxyType);
        Assert.Equal(firstProxy.MemberCount, clonedProxy.MemberCount);

        BakingResult writeA = BakedCatalogBuilder.Generate(options with { OutputDirectory = tempA.PathOf("fresh-a") });
        BakingResult writeB = BakedCatalogBuilder.Generate(options with { OutputDirectory = tempA.PathOf("fresh-b") });
        Assert.True(writeA.Success, string.Join("\n", writeA.Diagnostics));
        Assert.True(writeB.Success, string.Join("\n", writeB.Diagnostics));
        Assert.Equal(File.ReadAllText(writeA.ApiProxySourcePath!), File.ReadAllText(writeB.ApiProxySourcePath!));
        Assert.Equal(File.ReadAllText(writeA.CatalogSourcePath!), File.ReadAllText(writeB.CatalogSourcePath!));
        Assert.Equal(File.ReadAllText(writeA.ProjectPath!), File.ReadAllText(writeB.ProjectPath!));
        Assert.Equal(File.ReadAllText(writeA.ManifestPath!), File.ReadAllText(writeB.ManifestPath!));
    }

    [Fact]
    public async Task BuildAsync_ConsumerMod_CompilesAndRegistersForwardingProxyAtRuntime()
    {
        CompiledConsumerCatalog compiled = await CompiledConsumer.Value;
        BakedApiProxyRegistry.Clear();
        try
        {
            Type catalogType = compiled.Assembly.GetType("StardewMAPI.Nx.Baked.GeneratedBakedModCatalog", throwOnError: true)!;
            object instance = Activator.CreateInstance(catalogType)!;
            var catalog = Assert.IsAssignableFrom<IBakedModCatalog>(instance);
            BakedModEntry entry = Assert.Single(catalog.Mods);
            Assert.Equal("fixture.consumer", entry.UniqueId);
            Assert.NotNull(entry.ModType);
            Assert.Equal("FixtureConsumerMod.ModEntry", entry.ModType.FullName);
            Assert.Equal("FixtureModConsumer", entry.ModType.Assembly.GetName().Name);
            Assert.Equal("/switch/StardewMAPI-nx/Mods/fixture.consumer", entry.DirectoryPath);

            Type registryType = compiled.Assembly.GetType("StardewMAPI.Nx.Baked.GeneratedApiProxyRegistry", throwOnError: true)!;
            Assert.True(typeof(IBakedProxyProvider).IsAssignableFrom(registryType));

            var proxyProvider = Assert.IsAssignableFrom<IBakedProxyProvider>(instance);
            proxyProvider.RegisterInterfaceProxies();
            Assert.Equal(1, BakedApiProxyRegistry.Count);

            var fake = new FakeGmcmApi();
            Assert.True(BakedApiProxyRegistry.TryCreate<IGenericModConfigMenuApi>(
                fake,
                "fixture.consumer",
                "spacechase0.GenericModConfigMenu",
                out IGenericModConfigMenuApi? api));
            Assert.NotNull(api);
            Assert.NotSame(fake, api);

            var manifest = new FakeManifest();
            bool resetCalled = false;
            bool saveCalled = false;
            Action reset = () => resetCalled = true;
            Action save = () => saveCalled = true;

            api!.Register(manifest, reset, save);
            var registered = Assert.Single(fake.Registered);
            Assert.Same(manifest, registered.Mod);
            Assert.Same(reset, registered.Reset);
            Assert.Same(save, registered.Save);
            Assert.False(registered.TitleScreenOnly);
            registered.Reset();
            registered.Save();
            Assert.True(resetCalled);
            Assert.True(saveCalled);

            api.Register(manifest, reset, save, titleScreenOnly: true);
            Assert.True(fake.Registered[1].TitleScreenOnly);

            Func<bool> getValue = () => true;
            Action<bool> setValue = _ => { };
            Func<string> name = () => "Enable feature";
            api.AddBoolOption(manifest, getValue, setValue, name);
            var option = Assert.Single(fake.BoolOptions);
            Assert.Same(manifest, option.Mod);
            Assert.Same(getValue, option.GetValue);
            Assert.Same(setValue, option.SetValue);
            Assert.Same(name, option.Name);
            Assert.Null(option.Tooltip);
            Assert.Null(option.FieldId);

            Func<string> tooltip = () => "Tooltip text";
            api.AddBoolOption(manifest, getValue, setValue, name, tooltip, "enable-feature");
            Assert.Same(tooltip, fake.BoolOptions[1].Tooltip);
            Assert.Equal("enable-feature", fake.BoolOptions[1].FieldId);

            Func<string> title = () => "Section";
            api.AddSectionTitle(manifest, title);
            var section = Assert.Single(fake.SectionTitles);
            Assert.Same(manifest, section.Mod);
            Assert.Same(title, section.Text);
            Assert.Null(section.Tooltip);

            api.AddSectionTitle(manifest, title, tooltip);
            Assert.Same(tooltip, fake.SectionTitles[1].Tooltip);
        }
        finally
        {
            BakedApiProxyRegistry.Clear();
        }
    }

    [Fact]
    public async Task NoJitInterfaceProxyFactory_UsesDirectCastForMatchingInterfaceAndBakedProxyOtherwise()
    {
        CompiledConsumerCatalog compiled = await CompiledConsumer.Value;
        BakedApiProxyRegistry.Clear();
        try
        {
            Type catalogType = compiled.Assembly.GetType("StardewMAPI.Nx.Baked.GeneratedBakedModCatalog", throwOnError: true)!;
            var proxyProvider = (IBakedProxyProvider)Activator.CreateInstance(catalogType)!;
            proxyProvider.RegisterInterfaceProxies();

            var monitor = new FakeMonitor();
            var factory = new NoJitInterfaceProxyFactory(monitor);

            var fake = new FakeGmcmApi();
            IGenericModConfigMenuApi proxy = factory.CreateProxy<IGenericModConfigMenuApi>(fake, "fixture.consumer", "spacechase0.GenericModConfigMenu");
            Assert.NotNull(proxy);
            Assert.NotSame(fake, proxy);
            proxy.Register(new FakeManifest(), () => { }, () => { });
            Assert.Single(fake.Registered);

            var direct = new DirectGmcmProvider();
            IGenericModConfigMenuApi resolved = factory.CreateProxy<IGenericModConfigMenuApi>(direct, "fixture.consumer", "spacechase0.GenericModConfigMenu");
            Assert.Same(direct, resolved);
            Assert.Empty(monitor.Messages);

            IDisposable? missing = factory.CreateProxy<IDisposable>(new object(), "fixture.consumer", "other.mod");
            Assert.Null(missing);
            var message = Assert.Single(monitor.Messages);
            Assert.Equal(LogLevel.Warn, message.Level);
            Assert.Contains("no baked proxy was generated", message.Message);
        }
        finally
        {
            BakedApiProxyRegistry.Clear();
        }
    }

    [Fact]
    public async Task BuildAsync_DuplicateInterfaceNames_GeneratesAliasedProxiesAndCompiles()
    {
        using var temp = new TempDirectory("proxy-duplicate");
        string modsRoot = temp.CreateDirectory("mods");
        foreach ((string uniqueId, string dll) in new[] { ("a.dup", "FixtureModDuplicateA.dll"), ("b.dup", "FixtureModDuplicateB.dll") })
        {
            string directory = temp.CreateDirectory($"mods/{uniqueId}");
            temp.CreateFile($"mods/{uniqueId}/manifest.json", BakingTestData.SourceManifest(uniqueId, entryDll: dll));
            File.Copy(BakingTestData.FixtureAssemblyPath(dll), Path.Combine(directory, dll), overwrite: true);
        }

        string output = temp.PathOf("out");
        BakingResult result = await BakedCatalogBuilder.BuildAsync(new BakingOptions
        {
            ModRoots = [modsRoot],
            OutputDirectory = output,
            SmapiAssemblyPath = BakingTestData.StubSmapiPath,
            Compile = true,
            Configuration = "Release",
            TargetFramework = "net8.0",
            ProjectName = "BakedModsDuplicateProxyCompile",
        });

        Assert.True(
            result.Success,
            string.Join("\n", result.Diagnostics) + "\n--- compile output ---\n" + (result.Compile?.Output ?? "<none>"));
        Assert.NotNull(result.Compile);
        Assert.True(result.Compile!.Success, result.Compile.Output);
        Assert.DoesNotContain(result.Diagnostics, diagnostic => diagnostic.Code == "API_PROXY_DUPLICATE_INTERFACE_NAME");

        BakedCatalogApiProxySummary proxies = Assert.IsType<BakedCatalogApiProxySummary>(result.Manifest!.ApiProxies);
        Assert.Equal(2, proxies.Interfaces.Count);
        BakedCatalogApiProxyRecord proxyA = Assert.Single(proxies.Interfaces, record => record.DeclaringAssembly == "FixtureModDuplicateA");
        BakedCatalogApiProxyRecord proxyB = Assert.Single(proxies.Interfaces, record => record.DeclaringAssembly == "FixtureModDuplicateB");
        Assert.Equal("Duplicate.Ns.IApi", proxyA.Interface);
        Assert.Equal("Duplicate.Ns.IApi", proxyB.Interface);
        Assert.Equal("modasm_FixtureModDuplicateA::Duplicate.Ns.IApi", proxyA.InterfaceType);
        Assert.Equal("modasm_FixtureModDuplicateB::Duplicate.Ns.IApi", proxyB.InterfaceType);
        Assert.NotEqual(proxyA.ProxyType, proxyB.ProxyType);

        string proxySource = File.ReadAllText(result.ApiProxySourcePath!);
        Assert.Contains("extern alias modasm_FixtureModDuplicateA;", proxySource);
        Assert.Contains("extern alias modasm_FixtureModDuplicateB;", proxySource);
        Assert.Contains("typeof(modasm_FixtureModDuplicateA::Duplicate.Ns.IApi)", proxySource);
        Assert.Contains("typeof(modasm_FixtureModDuplicateB::Duplicate.Ns.IApi)", proxySource);

        string projectXml = File.ReadAllText(result.ProjectPath!);
        Assert.Contains("<Aliases>global,modasm_FixtureModDuplicateA</Aliases>", projectXml);
        Assert.Contains("<Aliases>global,modasm_FixtureModDuplicateB</Aliases>", projectXml);
    }

    [Fact]
    public void Generate_CommentedManifest_ResolvesModUniqueId()
    {
        using var temp = new TempDirectory("proxy-commented-manifest");
        string modsRoot = BakingTestData.CreateSingleModRoot(temp, "fixture.commented", "FixtureModConsumer.dll");
        string manifestPath = Path.Combine(modsRoot, "fixture.commented", "manifest.json");
        File.WriteAllText(
            manifestPath,
            """
            /* leading block comment */
            {
              // line comment
              "Name": "Commented",
              "Author": "Baking Tests",
              "Version": "1.0.0",
              "Description": "Commented manifest",
              "UniqueID": "fixture.commented",
              "EntryDll": "FixtureModConsumer.dll",
              "Dependencies": [],
            }
            """);

        BakedCatalogGenerationResult result = BakedModCatalogGenerator.Generate(new BakingOptions
        {
            ModRoots = [modsRoot],
            OutputDirectory = temp.PathOf("out"),
            SmapiAssemblyPath = BakingTestData.StubSmapiPath,
        });

        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        ApiScannedAssembly assembly = Assert.Single(result.ApiProxyGeneration!.Report.Assemblies, item => item.AssemblyName == "FixtureModConsumer");
        Assert.Equal("fixture.commented", assembly.ModUniqueId);
        ApiRequestInfo request = Assert.Single(result.ApiProxyGeneration.Report.Requests);
        Assert.Equal("fixture.commented", request.ConsumerModUniqueId);
    }

    private static string CopyStubSmapiToIsolatedDirectory(TempDirectory temp)
    {
        string directory = temp.CreateDirectory("smapi");
        string path = Path.Combine(directory, "StardewModdingAPI.dll");
        File.Copy(BakingTestData.StubSmapiPath, path, overwrite: true);
        return path;
    }

    private static async Task<CompiledConsumerCatalog> CompileConsumerCatalogAsync()
    {
        var temp = new TempDirectory("proxy-runtime");
        AppDomain.CurrentDomain.ProcessExit += (_, _) => temp.Dispose();
        string modsRoot = BakingTestData.CreateSingleModRoot(temp, "fixture.consumer", "FixtureModConsumer.dll");
        string output = temp.PathOf("out");
        BakingResult result = await BakedCatalogBuilder.BuildAsync(new BakingOptions
        {
            ModRoots = [modsRoot],
            OutputDirectory = output,
            SmapiAssemblyPath = BakingTestData.StubSmapiPath,
            Compile = true,
            Configuration = "Release",
            TargetFramework = "net8.0",
            ProjectName = "BakedModsConsumerProxyRuntime",
        });
        if (!result.Success || result.Compile?.AssemblyPath is null)
        {
            throw new InvalidOperationException(
                "Baking with proxies failed: "
                + string.Join("; ", result.Diagnostics)
                + "\n"
                + (result.Compile?.Output ?? string.Empty));
        }

        Assembly assembly = AssemblyLoadContext.Default.LoadFromAssemblyPath(result.Compile.AssemblyPath);
        return new CompiledConsumerCatalog(assembly, result.Manifest!, result.ApiProxySourcePath!);
    }

    private static string ComputeSha256(string text)
        => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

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

    private sealed record CompiledConsumerCatalog(Assembly Assembly, BakedCatalogManifest Manifest, string ProxySourcePath);

    private sealed class FakeManifest : IManifest
    {
        public string Name => "Fake Mod";

        public string Description => "Fake manifest";

        public string Author => "Tests";

        public ISemanticVersion Version { get; } = new SemanticVersion("1.0.0");

        public ISemanticVersion? MinimumApiVersion => null;

        public ISemanticVersion? MinimumGameVersion => null;

        public string UniqueID => "fixture.fake";

        public string? EntryDll => null;

        public IManifestContentPackFor? ContentPackFor => null;

        public IManifestDependency[] Dependencies => [];

        public string[] UpdateKeys => [];

        public IDictionary<string, object> ExtraFields { get; } = new Dictionary<string, object>();
    }

    private sealed class FakeGmcmApi
    {
        public List<(IManifest Mod, Action Reset, Action Save, bool TitleScreenOnly)> Registered { get; } = [];

        public List<(IManifest Mod, Func<bool> GetValue, Action<bool> SetValue, Func<string> Name, Func<string>? Tooltip, string? FieldId)> BoolOptions { get; } = [];

        public List<(IManifest Mod, Func<string> Text, Func<string>? Tooltip)> SectionTitles { get; } = [];

        public void Register(IManifest mod, Action reset, Action save, bool titleScreenOnly)
            => this.Registered.Add((mod, reset, save, titleScreenOnly));

        public void AddBoolOption(IManifest mod, Func<bool> getValue, Action<bool> setValue, Func<string> name, Func<string> tooltip, string fieldId)
            => this.BoolOptions.Add((mod, getValue, setValue, name, tooltip, fieldId));

        public void AddSectionTitle(IManifest mod, Func<string> text, Func<string> tooltip)
            => this.SectionTitles.Add((mod, text, tooltip));
    }

    private sealed class DirectGmcmProvider : IGenericModConfigMenuApi
    {
        public void Register(IManifest mod, Action reset, Action save, bool titleScreenOnly = false)
        {
        }

        public void AddBoolOption(IManifest mod, Func<bool> getValue, Action<bool> setValue, Func<string> name, Func<string>? tooltip = null, string? fieldId = null)
        {
        }

        public void AddSectionTitle(IManifest mod, Func<string> text, Func<string>? tooltip = null)
        {
        }
    }

    private sealed class FakeMonitor : IMonitor
    {
        public List<(string Message, LogLevel Level)> Messages { get; } = [];

        public void Log(string message, LogLevel level) => this.Messages.Add((message, level));
    }
}
