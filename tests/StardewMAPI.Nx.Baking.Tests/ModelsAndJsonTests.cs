using System.Text.Json;
using StardewMAPI.Nx.Core;
using Xunit;

namespace StardewMAPI.Nx.Baking.Tests;

public sealed class ModelsAndJsonTests
{
    [Fact]
    public void ManifestJson_RoundTrip_IsStable()
    {
        var manifest = new BakedCatalogManifest
        {
            Schema = BakedCatalogManifest.CurrentSchema,
            Namespace = "StardewMAPI.Nx.Baked",
            CatalogClass = "GeneratedBakedModCatalog",
            Mods =
            [
                new BakedCatalogModRecord
                {
                    UniqueID = "a.alpha",
                    Name = "Alpha Mod",
                    Version = "1.4.0",
                    Directory = @"C:\mods\Alpha Mod",
                    HostDirectory = "sdmc:/switch/StardewMAPI-nx/Mods/Alpha Mod",
                    IsContentPack = false,
                    EntryType = "FixtureModAlpha.ModEntry",
                    AssemblyName = "FixtureModAlpha",
                    EntryDll = "FixtureModAlpha.dll",
                    Hash = new string('a', 64),
                },
                new BakedCatalogModRecord
                {
                    UniqueID = "b.pack",
                    Name = "Pack",
                    Version = "1.0.0",
                    Directory = @"C:\mods\Pack",
                    HostDirectory = "sdmc:/switch/StardewMAPI-nx/Mods/Pack",
                    IsContentPack = true,
                    ContentPackFor = "Pathoschild.ContentPatcher",
                },
            ],
            PatchPlanPath = "patch-plan.json",
            PatchPlanEntryCount = 2,
            GeneratedFiles = ["BakedModCatalog.g.cs", "BakedMods.csproj", "patch-plan.json", "baked-catalog.json"],
        };

        string json = BakingJson.SerializeManifest(manifest);
        Assert.DoesNotContain("\r\n", json);
        Assert.Contains("\"schema\": \"stardewmapi-nx.baked-catalog/1\"", json);
        Assert.Contains("\"uniqueId\": \"a.alpha\"", json);
        Assert.Contains("\"hostDirectory\": \"sdmc:/switch/StardewMAPI-nx/Mods/Alpha Mod\"", json);
        Assert.Contains("\"hash\": \"aaaaaaaa", json);
        Assert.Contains("\"entryType\": \"FixtureModAlpha.ModEntry\"", json);
        Assert.Contains("\"contentPackFor\": \"Pathoschild.ContentPatcher\"", json);
        Assert.Contains("\"patchPlanPath\": \"patch-plan.json\"", json);
        Assert.Contains("\"generatedFiles\": [", json);

        BakedCatalogManifest? roundTripped = BakingJson.DeserializeManifest(json);
        Assert.NotNull(roundTripped);
        Assert.Equal(BakedCatalogManifest.CurrentSchema, roundTripped!.Schema);
        Assert.Equal("StardewMAPI.Nx.Baked", roundTripped.Namespace);
        Assert.Equal("GeneratedBakedModCatalog", roundTripped.CatalogClass);
        Assert.Equal(2, roundTripped.Mods.Count);
        Assert.Equal(manifest.Mods[0], roundTripped.Mods[0]);
        Assert.Equal(manifest.Mods[1], roundTripped.Mods[1]);
        Assert.Equal("patch-plan.json", roundTripped.PatchPlanPath);
        Assert.Equal(2, roundTripped.PatchPlanEntryCount);
        Assert.Equal(manifest.GeneratedFiles, roundTripped.GeneratedFiles);
        Assert.Equal(json, BakingJson.SerializeManifest(roundTripped));
    }

    [Fact]
    public void ManifestJson_WithApiProxies_RoundTripsSummary()
    {
        var manifest = new BakedCatalogManifest
        {
            Namespace = "StardewMAPI.Nx.Baked",
            CatalogClass = "GeneratedBakedModCatalog",
            ApiProxies = new BakedCatalogApiProxySummary
            {
                SourceFile = "GeneratedApiProxies.g.cs",
                ReportFile = "api-proxies.json",
                Namespace = "StardewMAPI.Nx.Baked",
                RegistryClass = "GeneratedApiProxyRegistry",
                RequestCount = 2,
                SourceHash = new string('b', 64),
                Interfaces =
                [
                    new BakedCatalogApiProxyRecord
                    {
                        Interface = "Ns.IGmcmApi",
                        InterfaceType = "global::Ns.IGmcmApi",
                        ProxyType = "StardewMAPI.Nx.Baked.GeneratedApiProxy_Ns_IGmcmApi",
                        DeclaringAssembly = "Mod",
                        RequestedBy = ["Mod"],
                        RequestedUniqueIds = ["provider.mod"],
                        MemberCount = 3,
                    },
                ],
            },
            GeneratedFiles = ["BakedModCatalog.g.cs", "GeneratedApiProxies.g.cs", "api-proxies.json", "BakedMods.csproj", "baked-catalog.json"],
        };

        string json = BakingJson.SerializeManifest(manifest);
        Assert.DoesNotContain("\r\n", json);
        Assert.Contains("\"apiProxies\": {", json);
        Assert.Contains("\"sourceFile\": \"GeneratedApiProxies.g.cs\"", json);
        Assert.Contains("\"reportFile\": \"api-proxies.json\"", json);
        Assert.Contains("\"requestCount\": 2", json);
        Assert.Contains("\"requestedUniqueIds\": [", json);
        Assert.Contains("\"memberCount\": 3", json);
        Assert.Contains("\"sourceHash\": \"bbbb", json);

        BakedCatalogManifest? roundTripped = BakingJson.DeserializeManifest(json);
        Assert.NotNull(roundTripped);
        BakedCatalogApiProxySummary proxies = Assert.IsType<BakedCatalogApiProxySummary>(roundTripped!.ApiProxies);
        Assert.Equal("GeneratedApiProxies.g.cs", proxies.SourceFile);
        Assert.Equal("api-proxies.json", proxies.ReportFile);
        Assert.Equal("StardewMAPI.Nx.Baked", proxies.Namespace);
        Assert.Equal("GeneratedApiProxyRegistry", proxies.RegistryClass);
        Assert.Equal(2, proxies.RequestCount);
        Assert.Equal(manifest.ApiProxies!.SourceHash, proxies.SourceHash);
        BakedCatalogApiProxyRecord record = Assert.Single(proxies.Interfaces);
        Assert.Equal("Ns.IGmcmApi", record.Interface);
        Assert.Equal("global::Ns.IGmcmApi", record.InterfaceType);
        Assert.Equal("StardewMAPI.Nx.Baked.GeneratedApiProxy_Ns_IGmcmApi", record.ProxyType);
        Assert.Equal("Mod", record.DeclaringAssembly);
        Assert.Equal(["Mod"], record.RequestedBy);
        Assert.Equal(["provider.mod"], record.RequestedUniqueIds);
        Assert.Equal(3, record.MemberCount);
        Assert.Equal(json, BakingJson.SerializeManifest(roundTripped));
    }

    [Fact]
    public void ResultJson_UsesSourceGeneratedContextAndStringSeverities()
    {
        var result = new BakingResult
        {
            Success = false,
            OutputDirectory = "out",
            FilesWritten = ["out/BakedModCatalog.g.cs"],
            Diagnostics =
            [
                new BakingDiagnostic { Severity = BakingSeverity.Error, Code = "ENTRY_TYPE_NOT_FOUND", Message = "No entry type.", ModId = "bad.mod" },
                new BakingDiagnostic { Severity = BakingSeverity.Warning, Code = "SMAPI_REFERENCE_OMITTED", Message = "No SMAPI reference." },
            ],
            Compile = new BakedCatalogCompileResult { Success = true, ExitCode = 0, Output = "ok", AssemblyPath = "out/bin/Release/net8.0/BakedMods.dll" },
        };

        string json = BakingJson.SerializeResult(result);
        Assert.DoesNotContain("\r\n", json);

        using JsonDocument document = JsonDocument.Parse(json);
        JsonElement root = document.RootElement;
        Assert.False(root.GetProperty("success").GetBoolean());
        Assert.Equal("out", root.GetProperty("outputDirectory").GetString());
        JsonElement diagnostics = root.GetProperty("diagnostics");
        Assert.Equal(2, diagnostics.GetArrayLength());
        Assert.Equal("Error", diagnostics[0].GetProperty("severity").GetString());
        Assert.Equal("ENTRY_TYPE_NOT_FOUND", diagnostics[0].GetProperty("code").GetString());
        Assert.Equal("bad.mod", diagnostics[0].GetProperty("modId").GetString());
        Assert.Equal("Warning", diagnostics[1].GetProperty("severity").GetString());
        Assert.True(root.GetProperty("compile").GetProperty("success").GetBoolean());
        Assert.False(root.TryGetProperty("manifest", out _));
    }

    [Fact]
    public void FromLoadedMod_MapsContentPackAndAssemblyMod()
    {
        var pack = new LoadedModInfo
        {
            UniqueID = "b.pack",
            Name = "Pack",
            Author = "Author",
            Version = "1.0.0",
            Kind = ModKind.ContentPack,
            Directory = @"C:\mods\Pack",
            ManifestPath = @"C:\mods\Pack\manifest.json",
            Description = "A content pack",
            Dependencies = ["Pathoschild.ContentPatcher", "a.alpha"],
        };

        BakedModSpec packSpec = BakedModSpec.FromLoadedMod(pack, "sdmc:/switch/StardewMAPI-nx/Mods/Pack");
        Assert.True(packSpec.IsContentPack);
        Assert.Equal("Pathoschild.ContentPatcher", packSpec.ContentPackFor);
        Assert.Equal("sdmc:/switch/StardewMAPI-nx/Mods/Pack", packSpec.HostDirectory);
        Assert.Null(packSpec.EntryDll);
        Assert.Null(packSpec.EntryDllPath);
        BakedModDependency packDependency = Assert.Single(packSpec.Dependencies);
        Assert.Equal("a.alpha", packDependency.UniqueID);
        Assert.True(packDependency.IsRequired);
        Assert.Null(packDependency.MinimumVersion);

        var mod = new LoadedModInfo
        {
            UniqueID = "a.alpha",
            Name = "Alpha",
            Author = "Author",
            Version = "1.4.0",
            Kind = ModKind.SourceMod,
            Directory = @"C:\mods\Alpha",
            ManifestPath = @"C:\mods\Alpha\manifest.json",
            EntryDll = "Alpha.dll",
            DllPath = @"C:\mods\Alpha\Alpha.dll",
            Dependencies = ["z.core"],
        };

        BakedModSpec modSpec = BakedModSpec.FromLoadedMod(mod);
        Assert.False(modSpec.IsContentPack);
        Assert.Null(modSpec.ContentPackFor);
        Assert.Equal("Alpha.dll", modSpec.EntryDll);
        Assert.Equal(@"C:\mods\Alpha\Alpha.dll", modSpec.EntryDllPath);
        Assert.Equal("z.core", Assert.Single(modSpec.Dependencies).UniqueID);
    }

    [Fact]
    public void FromManifest_PreservesDependencyFlagsAndVersions()
    {
        const string manifestJson = """
            {
              "Name": "Sample Mod",
              "Author": "Tests",
              "Version": "1.2.3-beta",
              "Description": "A sample mod",
              "UniqueID": "sample.mod",
              "EntryDll": "SampleMod.dll",
              "MinimumApiVersion": "4.0.0",
              "MinimumGameVersion": "1.6.0",
              "Dependencies": [
                { "UniqueID": "core.mod", "MinimumVersion": "2.0.0", "IsRequired": true },
                { "UniqueID": "optional.mod", "IsRequired": false }
              ],
              "UpdateKeys": [ "Nexus:1", "GitHub:owner/repo" ]
            }
            """;
        ManifestParseResult parsed = ModManifestParser.Parse(manifestJson);
        Assert.True(parsed.Success, string.Join("; ", parsed.Errors));

        BakedModSpec spec = BakedModSpec.FromManifest(parsed.Manifest!, @"C:\mods\Sample", @"C:\mods\Sample\SampleMod.dll");
        Assert.Equal("sample.mod", spec.UniqueID);
        Assert.Equal("Sample Mod", spec.Name);
        Assert.Equal("Tests", spec.Author);
        Assert.Equal("1.2.3-beta", spec.Version);
        Assert.Equal("SampleMod.dll", spec.EntryDll);
        Assert.Equal(@"C:\mods\Sample\SampleMod.dll", spec.EntryDllPath);
        Assert.Equal("4.0.0", spec.MinimumApiVersion);
        Assert.Equal("1.6.0", spec.MinimumGameVersion);
        Assert.Equal(["Nexus:1", "GitHub:owner/repo"], spec.UpdateKeys);
        Assert.Equal(2, spec.Dependencies.Count);
        Assert.Equal("core.mod", spec.Dependencies[0].UniqueID);
        Assert.Equal("2.0.0", spec.Dependencies[0].MinimumVersion);
        Assert.True(spec.Dependencies[0].IsRequired);
        Assert.Equal("optional.mod", spec.Dependencies[1].UniqueID);
        Assert.Null(spec.Dependencies[1].MinimumVersion);
        Assert.False(spec.Dependencies[1].IsRequired);
    }

    [Fact]
    public void Generate_ContentPackWithEntryType_WarnsAndIgnoresType()
    {
        using var temp = new TempDirectory("pack-entry-type");

        BakedCatalogGenerationResult result = BakedModCatalogGenerator.Generate(new BakingOptions
        {
            Mods =
            [
                new BakedModSpec
                {
                    UniqueID = "b.pack",
                    Name = "Pack",
                    Author = "Baking Tests",
                    Version = "1.0.0",
                    ContentPackFor = "Pathoschild.ContentPatcher",
                    EntryType = "Some.Ignored.Entry",
                },
            ],
            SmapiAssemblyPath = BakingTestData.StubSmapiPath,
        });

        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        Assert.Contains(result.Diagnostics, diagnostic => diagnostic.Code == "CONTENT_PACK_ENTRY_TYPE_IGNORED" && diagnostic.Severity == BakingSeverity.Warning);
        Assert.Null(result.Manifest!.Mods[0].EntryType);
        Assert.True(result.Manifest.Mods[0].IsContentPack);
        Assert.Contains("ModType: null", result.Source);
    }

    [Fact]
    public void Generate_ProxyRegistrations_EmitRegisterCalls()
    {
        using var temp = new TempDirectory("proxy");

        BakedCatalogGenerationResult result = BakedModCatalogGenerator.Generate(new BakingOptions
        {
            Mods =
            [
                new BakedModSpec
                {
                    UniqueID = "b.pack",
                    Name = "Pack",
                    Author = "Baking Tests",
                    Version = "1.0.0",
                    ContentPackFor = "Pathoschild.ContentPatcher",
                },
            ],
            ProxyRegistrations =
            [
                new BakedProxyRegistration { InterfaceType = "Some.Namespace.IApi", ProxyType = "Some.Namespace.GeneratedProxy" },
                new BakedProxyRegistration { InterfaceType = "global::Other.IApi", ProxyType = "global::Other.Proxy" },
            ],
            SmapiAssemblyPath = BakingTestData.StubSmapiPath,
        });

        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        string source = result.Source!;
        Assert.Contains("typeof(global::Some.Namespace.IApi)", source);
        Assert.Contains("(instance, sourceModId, targetModId) => new global::Some.Namespace.GeneratedProxy(instance, sourceModId, targetModId)", source);
        Assert.Contains("typeof(global::Other.IApi)", source);
        Assert.Contains("new global::Other.Proxy(instance, sourceModId, targetModId)", source);
    }

    [Fact]
    public void Generate_InvalidProxyRegistration_Fails()
    {
        BakedCatalogGenerationResult result = BakedModCatalogGenerator.Generate(new BakingOptions
        {
            Mods =
            [
                new BakedModSpec
                {
                    UniqueID = "b.pack",
                    Name = "Pack",
                    Author = "Baking Tests",
                    Version = "1.0.0",
                    ContentPackFor = "Pathoschild.ContentPatcher",
                },
            ],
            ProxyRegistrations =
            [
                new BakedProxyRegistration { InterfaceType = "Not A Type", ProxyType = "Some.Proxy" },
            ],
            SmapiAssemblyPath = BakingTestData.StubSmapiPath,
        });

        Assert.False(result.Success);
        Assert.Contains(result.Diagnostics, diagnostic => diagnostic.Code == "INVALID_PROXY_REGISTRATION");
    }

    [Fact]
    public void Generate_CustomNamespaceAndKeywordClass_EscapeIdentifiers()
    {
        BakedCatalogGenerationResult result = BakedModCatalogGenerator.Generate(new BakingOptions
        {
            Mods =
            [
                new BakedModSpec
                {
                    UniqueID = "b.pack",
                    Name = "Pack",
                    Author = "Baking Tests",
                    Version = "1.0.0",
                    ContentPackFor = "Pathoschild.ContentPatcher",
                },
            ],
            Namespace = "Custom.event.Ns",
            CatalogClassName = "class",
            SmapiAssemblyPath = BakingTestData.StubSmapiPath,
        });

        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        Assert.Contains("namespace Custom.@event.Ns;", result.Source);
        Assert.Contains("public sealed class @class", result.Source);
        Assert.Equal("Custom.@event.Ns", result.Manifest!.Namespace);
        Assert.Equal("@class", result.Manifest.CatalogClass);
    }
}
