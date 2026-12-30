using System.Reflection;
using System.Runtime.Loader;
using System.Security.Cryptography;
using Mono.Cecil;
using Newtonsoft.Json.Linq;
using StardewMAPI.Nx.Baking.Cli;
using StardewModdingAPI;
using StardewModdingAPI.Hosting;
using Xunit;

namespace StardewMAPI.Nx.Baking.Tests;

public sealed class AuditRegressionTests
{
    private static string Sha256(string path)
    {
        using FileStream stream = File.OpenRead(path);
        return Convert.ToHexStringLower(SHA256.HashData(stream));
    }

    private static void CopyFixture(TempDirectory temp, string relativeDirectory, string fixtureDll, string? targetName = null)
    {
        string directory = temp.CreateDirectory(relativeDirectory);
        File.Copy(BakingTestData.FixtureAssemblyPath(fixtureDll), Path.Combine(directory, targetName ?? fixtureDll), overwrite: true);
    }

    private static void MakeEntryInternal(string dllPath)
    {
        using var assembly = AssemblyDefinition.ReadAssembly(dllPath, new ReaderParameters { InMemory = true });
        TypeDefinition entry = assembly.MainModule.GetType("FixtureModZulu.ModEntry")!;
        entry.Attributes = (entry.Attributes & ~Mono.Cecil.TypeAttributes.VisibilityMask) | Mono.Cecil.TypeAttributes.NotPublic;
        assembly.Write(dllPath + ".tmp");
        File.Move(dllPath + ".tmp", dllPath, overwrite: true);
    }

    [Fact]
    public async Task Cli_DefaultIsLenient_AndStrictFlagRestoresAllOrNothing()
    {
        using var temp = new TempDirectory("cli-lenient");
        CopyFixture(temp, "mods/Good", "FixtureModAlpha.dll");
        temp.CreateFile("mods/Good/manifest.json", BakingTestData.SourceManifest("good.mod", entryDll: "FixtureModAlpha.dll"));
        temp.CreateFile("mods/Bad/manifest.json", BakingTestData.SourceManifest("bad.mod", entryDll: "Missing.dll"));

        int lenientExit = await Program.RunAsync(
            ["generate", "--mods", temp.PathOf("mods"), "--output", temp.PathOf("out-lenient"), "--smapi-dll", BakingTestData.StubSmapiPath],
            new StringWriter(),
            new StringWriter());
        Assert.Equal(0, lenientExit);

        int strictExit = await Program.RunAsync(
            ["generate", "--mods", temp.PathOf("mods"), "--output", temp.PathOf("out-strict"), "--smapi-dll", BakingTestData.StubSmapiPath, "--strict"],
            new StringWriter(),
            new StringWriter());
        Assert.Equal(1, strictExit);
    }

    [Fact]
    public void Generate_LenientMode_SkipsBadModAndBakesHealthyMods()
    {
        using var temp = new TempDirectory("lenient-mods");
        CopyFixture(temp, "mods/GoodOne", "FixtureModAlpha.dll");
        temp.CreateFile("mods/GoodOne/manifest.json", BakingTestData.SourceManifest("good.one", entryDll: "FixtureModAlpha.dll"));
        CopyFixture(temp, "mods/GoodTwo", "FixtureModZulu.dll");
        temp.CreateFile("mods/GoodTwo/manifest.json", BakingTestData.SourceManifest("good.two", entryDll: "FixtureModZulu.dll"));
        CopyFixture(temp, "mods/BadMod", "FixtureModMulti.dll");
        temp.CreateFile(
            "mods/BadMod/manifest.json",
            BakingTestData.SourceManifest(
                "bad.mod",
                entryDll: "FixtureModMulti.dll",
                dependenciesJson: "[{ \"UniqueID\": \"Missing.Framework\", \"IsRequired\": true }]"));

        var strict = BakedModCatalogGenerator.Generate(new BakingOptions
        {
            ModRoots = [temp.PathOf("mods")],
            SmapiAssemblyPath = BakingTestData.StubSmapiPath,
        });
        Assert.False(strict.Success);
        Assert.Contains(strict.Diagnostics, d => d.Code == "MOD_RESOLUTION" && d.Message.Contains("bad.mod"));

        var lenient = BakedModCatalogGenerator.Generate(new BakingOptions
        {
            ModRoots = [temp.PathOf("mods")],
            SmapiAssemblyPath = BakingTestData.StubSmapiPath,
            SkipInvalidMods = true,
        });
        Assert.True(lenient.Success, string.Join("\n", lenient.Diagnostics));
        Assert.Equal(["good.one", "good.two"], lenient.Manifest!.Mods.Select(m => m.UniqueID).OrderBy(id => id).ToArray());
        Assert.Contains(lenient.Diagnostics, d => d.ModId == "bad.mod" || d.Message.Contains("bad.mod"));
    }

    [Fact]
    public void Generate_LenientMode_DowngradesProxyErrorsAndKeepsHealthyProxies()
    {
        using var temp = new TempDirectory("lenient-proxy");
        string modsRoot = temp.CreateDirectory("mods");
        CopyFixture(temp, "mods/Consumer", "FixtureModConsumer.dll");
        temp.CreateFile("mods/Consumer/manifest.json", BakingTestData.SourceManifest("fixture.consumer", entryDll: "FixtureModConsumer.dll"));
        CopyFixture(temp, "mods/Shared", "FixtureModSharedConsumer.dll");
        temp.CreateFile("mods/Shared/manifest.json", BakingTestData.SourceManifest("fixture.sharedconsumer", entryDll: "FixtureModSharedConsumer.dll"));
        string smapiDirectory = temp.CreateDirectory("smapi");
        string smapiPath = Path.Combine(smapiDirectory, "StardewModdingAPI.dll");
        File.Copy(BakingTestData.StubSmapiPath, smapiPath, overwrite: true);

        var strict = BakedModCatalogGenerator.Generate(new BakingOptions
        {
            ModRoots = [modsRoot],
            SmapiAssemblyPath = smapiPath,
            EnableApiProxies = true,
        });
        Assert.False(strict.Success);
        Assert.Contains(strict.Diagnostics, d => d.Code == "API_PROXY_INTERFACE_NOT_RESOLVED" && d.Severity == BakingSeverity.Error);

        var lenient = BakedModCatalogGenerator.Generate(new BakingOptions
        {
            ModRoots = [modsRoot],
            SmapiAssemblyPath = smapiPath,
            EnableApiProxies = true,
            SkipInvalidMods = true,
        });
        Assert.True(lenient.Success, string.Join("\n", lenient.Diagnostics));
        Assert.Contains(lenient.Diagnostics, d => d.Code == "API_PROXY_INTERFACE_NOT_RESOLVED" && d.Severity == BakingSeverity.Warning);
        Assert.NotNull(lenient.ApiProxySource);
        Assert.Contains("IGenericModConfigMenuApi", lenient.ApiProxySource);
    }

    [Fact]
    public async Task BuildAsync_ExtraFieldsContainers_AreJObjectAndJArray()
    {
        using var temp = new TempDirectory("extra-fields");
        string modsRoot = temp.CreateDirectory("mods");
        CopyFixture(temp, "mods/ExtraMod", "FixtureModAlpha.dll");
        temp.CreateFile(
            "mods/ExtraMod/manifest.json",
            """
            {
              "Name": "Extra Mod",
              "Author": "Tester",
              "Version": "1.0.0",
              "UniqueID": "extra.mod",
              "EntryDll": "FixtureModAlpha.dll",
              "Custom": { "A": 1 },
              "Tags": [ "x", "y" ]
            }
            """);

        BakingResult result = await BakedCatalogBuilder.BuildAsync(new BakingOptions
        {
            ModRoots = [modsRoot],
            OutputDirectory = temp.PathOf("out"),
            SmapiAssemblyPath = BakingTestData.StubSmapiPath,
            Compile = true,
            EnableBootstrap = false,
            ProjectName = "BakedModsExtraFields",
            TargetFramework = "net8.0",
        });

        Assert.True(result.Success, string.Join("\n", result.Diagnostics) + "\n" + result.Compile?.Output);
        Assembly assembly = AssemblyLoadContext.Default.LoadFromAssemblyPath(result.Compile!.AssemblyPath!);
        Type catalogType = assembly.GetType("StardewMAPI.Nx.Baked.GeneratedBakedModCatalog", throwOnError: true)!;
        var catalog = (IBakedModCatalog)Activator.CreateInstance(catalogType)!;
        IManifest manifest = catalog.Mods.Single().Manifest;
        JObject custom = Assert.IsType<JObject>(manifest.ExtraFields["Custom"]);
        Assert.Equal("1", custom["A"]!.ToString());
        JArray tags = Assert.IsType<JArray>(manifest.ExtraFields["Tags"]);
        Assert.Equal(2, tags.Count);
        Assert.Equal("\"x\"", tags[0].ToString());
    }

    [Fact]
    public void Generate_CaseInsensitiveEntryDll_ResolvesAndHashesActualFile()
    {
        using var temp = new TempDirectory("case-entry");
        CopyFixture(temp, "mods/CaseMod", "FixtureModAlpha.dll");
        temp.CreateFile(
            "mods/CaseMod/Manifest.json",
            BakingTestData.SourceManifest("case.mod", entryDll: "fixturemodalpha.dll"));

        BakedCatalogGenerationResult result = BakedModCatalogGenerator.Generate(new BakingOptions
        {
            ModRoots = [temp.PathOf("mods")],
            SmapiAssemblyPath = BakingTestData.StubSmapiPath,
        });

        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        BakedCatalogModRecord mod = Assert.Single(result.Manifest!.Mods);
        Assert.Equal("FixtureModAlpha.ModEntry", mod.EntryType);
        Assert.Equal(Sha256(temp.PathOf("mods/CaseMod/FixtureModAlpha.dll")), mod.Hash);
    }

    [Fact]
    public void Generate_ManifestValidationParity_RejectsInvalidModsAndExplicitSpecs()
    {
        using var temp = new TempDirectory("manifest-parity");
        temp.CreateFile(
            "root/BadSlug/manifest.json",
            BakingTestData.SourceManifest("Bad:Id", entryDll: "FixtureModAlpha.dll"));
        CopyFixture(temp, "root/BadSlug", "FixtureModAlpha.dll");
        temp.CreateFile(
            "root/ZeroVersion/manifest.json",
            BakingTestData.SourceManifest("zero.version", version: "0.0.0", entryDll: "FixtureModZulu.dll"));
        CopyFixture(temp, "root/ZeroVersion", "FixtureModZulu.dll");
        temp.CreateFile(
            "root/NestedDll/manifest.json",
            BakingTestData.SourceManifest("nested.dll", entryDll: "bin/Mod.dll"));

        BakedCatalogGenerationResult discovered = BakedModCatalogGenerator.Generate(new BakingOptions
        {
            ModRoots = [temp.PathOf("root")],
            SmapiAssemblyPath = BakingTestData.StubSmapiPath,
        });

        Assert.False(discovered.Success);
        string text = string.Join("\n", discovered.Diagnostics);
        Assert.Contains("IDs must only contain letters", text);
        Assert.Contains("0.0.0", text);
        Assert.Contains("file name", text);

        BakedCatalogGenerationResult explicitResult = BakedModCatalogGenerator.Generate(new BakingOptions
        {
            Mods =
            [
                new BakedModSpec
                {
                    UniqueID = "Bad:Id",
                    Name = "Bad",
                    Version = "0.0.0",
                    Directory = temp.PathOf("root/BadSlug"),
                    EntryDll = "bin/Mod.dll",
                },
            ],
            SmapiAssemblyPath = BakingTestData.StubSmapiPath,
        });

        Assert.False(explicitResult.Success);
        Assert.Contains(explicitResult.Diagnostics, d => d.Code == "MOD_INVALID" && d.Message.Contains("IDs must only contain"));
        Assert.Contains(explicitResult.Diagnostics, d => d.Code == "MOD_INVALID_VERSION");
        Assert.Contains(explicitResult.Diagnostics, d => d.Code == "MOD_INVALID" && d.Message.Contains("file name"));
    }

    [Fact]
    public void Generate_RuntimeCompatibilityAndOptionalMinVersion_AreEnforced()
    {
        using var temp = new TempDirectory("compat");
        CopyFixture(temp, "api/Mod", "FixtureModAlpha.dll");
        temp.CreateFile(
            "api/Mod/manifest.json",
            BakingTestData.SourceManifest("api.mod", entryDll: "FixtureModAlpha.dll", minimumApiVersion: "99.0.0"));
        BakedCatalogGenerationResult api = BakedModCatalogGenerator.Generate(new BakingOptions
        {
            ModRoots = [temp.PathOf("api")],
            SmapiAssemblyPath = BakingTestData.StubSmapiPath,
        });
        Assert.False(api.Success);
        Assert.Contains(api.Diagnostics, d => d.Code == "MOD_INCOMPATIBLE" && d.Message.Contains("99.0.0"));

        CopyFixture(temp, "game/Mod", "FixtureModAlpha.dll");
        temp.CreateFile(
            "game/Mod/manifest.json",
            BakingTestData.SourceManifest("game.mod", entryDll: "FixtureModAlpha.dll", minimumGameVersion: "99.0.0"));
        BakedCatalogGenerationResult game = BakedModCatalogGenerator.Generate(new BakingOptions
        {
            ModRoots = [temp.PathOf("game")],
            SmapiAssemblyPath = BakingTestData.StubSmapiPath,
        });
        Assert.False(game.Success);
        Assert.Contains(game.Diagnostics, d => d.Code == "MOD_INCOMPATIBLE" && d.Message.Contains("99.0.0"));

        CopyFixture(temp, "opt/Lib", "FixtureModAlpha.dll");
        temp.CreateFile("opt/Lib/manifest.json", BakingTestData.SourceManifest("opt.lib", version: "1.5.0", entryDll: "FixtureModAlpha.dll"));
        CopyFixture(temp, "opt/User", "FixtureModZulu.dll");
        temp.CreateFile(
            "opt/User/manifest.json",
            BakingTestData.SourceManifest(
                "opt.user",
                entryDll: "FixtureModZulu.dll",
                dependenciesJson: "[{ \"UniqueID\": \"opt.lib\", \"MinimumVersion\": \"2.0.0\", \"IsRequired\": false }]"));
        BakedCatalogGenerationResult optionalResult = BakedModCatalogGenerator.Generate(new BakingOptions
        {
            ModRoots = [temp.PathOf("opt")],
            SmapiAssemblyPath = BakingTestData.StubSmapiPath,
            SkipInvalidMods = true,
        });
        Assert.True(optionalResult.Success, string.Join("\n", optionalResult.Diagnostics));
        Assert.Equal(["opt.lib"], optionalResult.Manifest!.Mods.Select(m => m.UniqueID).ToArray());
        Assert.Contains(optionalResult.Diagnostics, d => d.Message.Contains("Requires dependency 'opt.lib' >= 2.0.0"));
    }

    [Fact]
    public void Generate_Publicize_HashMatchesRewrittenDll_AndFailureRestoresOriginal()
    {
        using var temp = new TempDirectory("publicize-hash");
        CopyFixture(temp, "ok/Mod", "FixtureModZulu.dll");
        string dll = temp.PathOf("ok/Mod/FixtureModZulu.dll");
        MakeEntryInternal(dll);

        BakedCatalogGenerationResult ok = BakedModCatalogGenerator.Generate(new BakingOptions
        {
            Mods =
            [
                new BakedModSpec
                {
                    UniqueID = "z.core",
                    Name = "Zulu",
                    Version = "1.0.0",
                    Directory = temp.PathOf("ok/Mod"),
                    EntryDll = "FixtureModZulu.dll",
                },
            ],
            SmapiAssemblyPath = BakingTestData.StubSmapiPath,
            PublicizeEntryTypes = true,
        });
        Assert.True(ok.Success, string.Join("\n", ok.Diagnostics));
        Assert.Equal(Sha256(dll), Assert.Single(ok.Manifest!.Mods).Hash);

        // Second bake: mod 1 gets publicized in place, then mod 2 fails on the duplicate assembly name -> restore mod 1.
        CopyFixture(temp, "fail/One", "FixtureModZulu.dll");
        string firstDll = temp.PathOf("fail/One/FixtureModZulu.dll");
        MakeEntryInternal(firstDll);
        byte[] originalBytes = File.ReadAllBytes(firstDll);
        CopyFixture(temp, "fail/Two", "FixtureModZulu.dll");

        BakedCatalogGenerationResult failed = BakedModCatalogGenerator.Generate(new BakingOptions
        {
            Mods =
            [
                new BakedModSpec
                {
                    UniqueID = "fail.one",
                    Name = "One",
                    Version = "1.0.0",
                    Directory = temp.PathOf("fail/One"),
                    EntryDll = "FixtureModZulu.dll",
                },
                new BakedModSpec
                {
                    UniqueID = "fail.two",
                    Name = "Two",
                    Version = "1.0.0",
                    Directory = temp.PathOf("fail/Two"),
                    EntryDll = "FixtureModZulu.dll",
                },
            ],
            SmapiAssemblyPath = BakingTestData.StubSmapiPath,
            PublicizeEntryTypes = true,
        });

        Assert.False(failed.Success);
        Assert.Contains(failed.Diagnostics, d => d.Code == "DUPLICATE_ASSEMBLY_NAME");
        Assert.Equal(originalBytes, File.ReadAllBytes(firstDll));
    }

    [Fact]
    public void Generate_EscapedNamespaceAndClassNameConflicts_AreHandledConsistently()
    {
        using var temp = new TempDirectory("escaped-names");
        string modsRoot = BakingTestData.CreateSingleModRoot(temp, "fixture.consumer", "FixtureModConsumer.dll");

        BakedCatalogGenerationResult escaped = BakedModCatalogGenerator.Generate(new BakingOptions
        {
            ModRoots = [modsRoot],
            SmapiAssemblyPath = BakingTestData.StubSmapiPath,
            Namespace = "@Foo",
            ProxySearchDirectories = [AppContext.BaseDirectory],
        });
        Assert.True(escaped.Success, string.Join("\n", escaped.Diagnostics));
        Assert.Contains("namespace @Foo;", escaped.Source);
        Assert.NotNull(escaped.ApiProxySource);

        BakedCatalogGenerationResult conflict = BakedModCatalogGenerator.Generate(new BakingOptions
        {
            ModRoots = [modsRoot],
            SmapiAssemblyPath = BakingTestData.StubSmapiPath,
            CatalogClassName = "Foo",
            BootstrapClassName = "@Foo",
        });
        Assert.False(conflict.Success);
        Assert.Contains(conflict.Diagnostics, d => d.Code == "BOOTSTRAP_CLASS_CONFLICT");

        BakedCatalogGenerationResult invalid = BakedModCatalogGenerator.Generate(new BakingOptions
        {
            ModRoots = [modsRoot],
            SmapiAssemblyPath = BakingTestData.StubSmapiPath,
            CatalogClassName = "@@Foo",
        });
        Assert.False(invalid.Success);
        Assert.Contains(invalid.Diagnostics, d => d.Code == "INVALID_CATALOG_CLASS");

        BakedCatalogGenerationResult registryConflict = BakedModCatalogGenerator.Generate(new BakingOptions
        {
            ModRoots = [modsRoot],
            SmapiAssemblyPath = BakingTestData.StubSmapiPath,
            CatalogClassName = "@GeneratedApiProxyRegistry",
            ProxySearchDirectories = [AppContext.BaseDirectory],
        });
        Assert.False(registryConflict.Success);
        Assert.Contains(registryConflict.Diagnostics, d => d.Code == "API_PROXY_CLASS_NAME_CONFLICT");
    }

    [Fact]
    public void Generate_StaleOutputsRemoved_OnRepeatedGenerate()
    {
        using var temp = new TempDirectory("stale-output");
        string modsRoot = BakingTestData.CreateSingleModRoot(temp, "fixture.consumer", "FixtureModConsumer.dll");
        string planPath = temp.CreateFile("plan.json", BakingTestData.PascalCaseArrayPlanJson);
        string output = temp.PathOf("out");
        var first = new BakingOptions
        {
            ModRoots = [modsRoot],
            OutputDirectory = output,
            SmapiAssemblyPath = BakingTestData.StubSmapiPath,
            PatchPlanPath = planPath,
            ProxySearchDirectories = [AppContext.BaseDirectory],
        };

        BakingResult firstResult = BakedCatalogBuilder.Generate(first);
        Assert.True(firstResult.Success, string.Join("\n", firstResult.Diagnostics));
        Assert.True(File.Exists(Path.Combine(output, "GeneratedApiProxies.g.cs")));
        Assert.True(File.Exists(Path.Combine(output, "BakedModBootstrap.g.cs")));
        Assert.True(File.Exists(Path.Combine(output, "patch-plan.json")));
        temp.CreateFile("out/bin/Release/net8.0/old.dll", "stale");

        BakingResult secondResult = BakedCatalogBuilder.Generate(first with
        {
            EnableApiProxies = false,
            EnableBootstrap = false,
            PatchPlanPath = null,
        });

        Assert.True(secondResult.Success, string.Join("\n", secondResult.Diagnostics));
        Assert.False(File.Exists(Path.Combine(output, "GeneratedApiProxies.g.cs")));
        Assert.False(File.Exists(Path.Combine(output, "api-proxies.json")));
        Assert.False(File.Exists(Path.Combine(output, "BakedModBootstrap.g.cs")));
        Assert.False(File.Exists(Path.Combine(output, "patch-plan.json")));
        Assert.False(Directory.Exists(Path.Combine(output, "bin")));
        Assert.All(secondResult.FilesWritten, path => Assert.True(File.Exists(path), path));
        Assert.Equal(3, secondResult.FilesWritten.Count);
    }

    [Fact]
    public void Generate_NestedSecondaryDll_IsScannedForGetApi()
    {
        using var temp = new TempDirectory("nested-dll-proxy");
        CopyFixture(temp, "mods/Nested", "FixtureModZulu.dll");
        temp.CreateFile("mods/Nested/manifest.json", BakingTestData.SourceManifest("nested.mod", entryDll: "FixtureModZulu.dll"));
        CopyFixture(temp, "mods/Nested/lib", "FixtureModConsumer.dll");

        BakedCatalogGenerationResult result = BakedModCatalogGenerator.Generate(new BakingOptions
        {
            ModRoots = [temp.PathOf("mods")],
            SmapiAssemblyPath = BakingTestData.StubSmapiPath,
            ProxySearchDirectories = [AppContext.BaseDirectory],
        });

        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        BakedCatalogApiProxySummary proxies = Assert.IsType<BakedCatalogApiProxySummary>(result.Manifest!.ApiProxies);
        Assert.Contains(proxies.Interfaces, i => i.Interface == "FixtureConsumerMod.IGenericModConfigMenuApi" && i.RequestedBy.Contains("FixtureModConsumer"));
        Assert.Contains("GeneratedApiProxy_FixtureModConsumer_FixtureConsumerMod_IGenericModConfigMenuApi", result.ApiProxySource);
    }

    [Fact]
    public void Generate_DllNameCollisionAcrossMods_ReportsErrorAndGeneratedMainCatches()
    {
        using var temp = new TempDirectory("dll-collision");
        CopyFixture(temp, "mods/Alpha", "FixtureModAlpha.dll", "Shared.dll");
        temp.CreateFile("mods/Alpha/manifest.json", BakingTestData.SourceManifest("coll.alpha", entryDll: "Shared.dll"));
        CopyFixture(temp, "mods/Beta", "FixtureModZulu.dll", "Shared.dll");
        temp.CreateFile("mods/Beta/manifest.json", BakingTestData.SourceManifest("coll.beta", entryDll: "Shared.dll"));

        BakedCatalogGenerationResult result = BakedModCatalogGenerator.Generate(new BakingOptions
        {
            ModRoots = [temp.PathOf("mods")],
            SmapiAssemblyPath = BakingTestData.StubSmapiPath,
        });

        Assert.False(result.Success);
        BakingDiagnostic collision = Assert.Single(result.Diagnostics, d => d.Code == "MOD_DLL_NAME_COLLISION");
        Assert.Equal(BakingSeverity.Error, collision.Severity);
        Assert.Contains("coll.alpha", collision.Message);
        Assert.Contains("coll.beta", collision.Message);

        BakedCatalogGenerationResult lenient = BakedModCatalogGenerator.Generate(new BakingOptions
        {
            ModRoots = [temp.PathOf("mods")],
            SmapiAssemblyPath = BakingTestData.StubSmapiPath,
            SkipInvalidMods = true,
        });
        Assert.True(lenient.Success, string.Join("\n", lenient.Diagnostics));
        Assert.Contains(lenient.Diagnostics, d => d.Code == "MOD_DLL_NAME_COLLISION");
        Assert.Contains("catch (global::System.Exception ex)", lenient.BootstrapSources[0].Content);
    }

    [Fact]
    public void Generate_ProtectedInternalNestedEntryType_RequiresAndAppliesPublicize()
    {
        using var temp = new TempDirectory("protected-internal");
        CopyFixture(temp, "no/Mod", "FixtureModProtectedInternal.dll");
        CopyFixture(temp, "yes/Mod", "FixtureModProtectedInternal.dll");

        BakedCatalogGenerationResult without = BakedModCatalogGenerator.Generate(new BakingOptions
        {
            Mods =
            [
                new BakedModSpec
                {
                    UniqueID = "nested.entry",
                    Name = "Nested",
                    Version = "1.0.0",
                    Directory = temp.PathOf("no/Mod"),
                    EntryDll = "FixtureModProtectedInternal.dll",
                },
            ],
            SmapiAssemblyPath = BakingTestData.StubSmapiPath,
            PublicizeEntryTypes = false,
        });
        Assert.False(without.Success);
        Assert.Contains(without.Diagnostics, d => d.Code == "ENTRY_TYPE_NOT_PUBLIC" && d.ModId == "nested.entry");

        BakedCatalogGenerationResult with = BakedModCatalogGenerator.Generate(new BakingOptions
        {
            Mods =
            [
                new BakedModSpec
                {
                    UniqueID = "nested.entry",
                    Name = "Nested",
                    Version = "1.0.0",
                    Directory = temp.PathOf("yes/Mod"),
                    EntryDll = "FixtureModProtectedInternal.dll",
                },
            ],
            SmapiAssemblyPath = BakingTestData.StubSmapiPath,
            PublicizeEntryTypes = true,
        });
        Assert.True(with.Success, string.Join("\n", with.Diagnostics));
        Assert.Equal("FixtureModProtectedInternal.Outer.ModEntry", Assert.Single(with.Manifest!.Mods).EntryType);
    }
}
