namespace StardewMAPI.Nx.Packaging.Tests;

public sealed class PlanSerializationTests
{
    private static BuildPlan CreateFullPlan(Renderer renderer = Renderer.Vulkan) => new()
    {
        SchemaVersion = 1,
        CreatedAt = new DateTimeOffset(2026, 12, 19, 12, 34, 56, TimeSpan.Zero),
        ToolVersion = "0.1.0",
        Game = new GameInfo
        {
            Path = @"C:\Games\Stardew Valley",
            Version = "1.6.15.13",
        },
        Renderer = renderer,
        ModRoots = [@"C:\Games\Stardew Valley\Mods"],
        Mods =
        [
            new PlannedMod
            {
                Id = "Example.Mod",
                Name = "Example Mod",
                Version = "1.2.3",
                Dll = @"C:\Games\Stardew Valley\Mods\ExampleMod\ExampleMod.dll",
                ContentPack = false,
            },
            new PlannedMod
            {
                Id = "Example.ContentPack",
                Name = "Example Content Pack",
                Version = "2.0.0",
                Dll = null,
                ContentPack = true,
            },
        ],
        SelectedPlugins = ["SwitchSmapi"],
        Stages =
        [
            new BuildStage
            {
                Id = "prepare",
                Name = "Prepare",
                Description = "Validate game files and mod manifests.",
                Status = BuildStageStatus.Done,
                Inputs = [@"C:\Games\Stardew Valley"],
                Outputs = ["build-plan.json", "modlist.json"],
                Command = "prepare",
                ScriptHint = "core",
            },
            new BuildStage
            {
                Id = "aot",
                Name = "AOT compile",
                Description = "Run mono-nx AOT/LLVM.",
                Status = BuildStageStatus.Pending,
                Inputs = ["modlist.json"],
                Outputs = ["aot.o"],
                Command = "aot",
                ScriptHint = "docker",
            },
            new BuildStage
            {
                Id = "link",
                Name = "Link",
                Description = "Link the NRO.",
                Status = BuildStageStatus.Skipped,
                Inputs = ["aot.o"],
                Outputs = ["StardewMAPI-nx.nro"],
            },
            new BuildStage
            {
                Id = "package",
                Name = "Package",
                Description = "Assemble SD payload.",
                Status = BuildStageStatus.Failed,
                Inputs = ["StardewMAPI-nx.nro"],
                Outputs = ["switch/StardewMAPI-nx.nro"],
            },
        ],
        Warnings = ["Example warning"],
        Errors = ["Example error"],
        OutputDir = @"C:\out\sd-root",
    };

    [Fact]
    public void Serialize_UsesCamelCaseAndWireEnumNames()
    {
        var json = PackagingJson.Serialize(CreateFullPlan());

        Assert.Contains("\"schemaVersion\": 1", json, StringComparison.Ordinal);
        Assert.Contains("\"createdAt\": \"2026-12-19T12:34:56+00:00\"", json, StringComparison.Ordinal);
        Assert.Contains("\"toolVersion\": \"0.1.0\"", json, StringComparison.Ordinal);
        Assert.Contains("\"game\": {", json, StringComparison.Ordinal);
        Assert.Contains("\"renderer\": \"vulkan\"", json, StringComparison.Ordinal);
        Assert.Contains("\"modRoots\": [", json, StringComparison.Ordinal);
        Assert.Contains("\"contentPack\": true", json, StringComparison.Ordinal);
        Assert.Contains("\"selectedPlugins\": [", json, StringComparison.Ordinal);
        Assert.Contains("\"status\": \"done\"", json, StringComparison.Ordinal);
        Assert.Contains("\"status\": \"pending\"", json, StringComparison.Ordinal);
        Assert.Contains("\"status\": \"skipped\"", json, StringComparison.Ordinal);
        Assert.Contains("\"status\": \"failed\"", json, StringComparison.Ordinal);
        Assert.Contains("\"scriptHint\": \"core\"", json, StringComparison.Ordinal);
        Assert.Contains("\"warnings\": [", json, StringComparison.Ordinal);
        Assert.Contains("\"errors\": [", json, StringComparison.Ordinal);
        Assert.Contains("\"outputDir\":", json, StringComparison.Ordinal);
        Assert.DoesNotContain("\"Status\"", json, StringComparison.Ordinal);
        Assert.DoesNotContain("\"SchemaVersion\"", json, StringComparison.Ordinal);
    }

    [Fact]
    public void Serialize_OpenGlRenderer_UsesOpenglWireName()
    {
        var json = PackagingJson.Serialize(CreateFullPlan(Renderer.OpenGl));

        Assert.Contains("\"renderer\": \"opengl\"", json, StringComparison.Ordinal);
        Assert.DoesNotContain("\"OpenGl\"", json, StringComparison.Ordinal);
    }

    [Fact]
    public void Serialize_DoesNotContainBomOrCrLf()
    {
        var json = PackagingJson.Serialize(CreateFullPlan());

        Assert.DoesNotContain("\r", json, StringComparison.Ordinal);
        Assert.False(json.StartsWith('\uFEFF'));
    }

    [Fact]
    public void RoundTrip_PreservesAllPlanFields()
    {
        var original = CreateFullPlan();
        var json = PackagingJson.Serialize(original);

        var roundTripped = PackagingJson.Deserialize<BuildPlan>(json);

        Assert.Equal(original.SchemaVersion, roundTripped.SchemaVersion);
        Assert.Equal(original.CreatedAt, roundTripped.CreatedAt);
        Assert.Equal(original.ToolVersion, roundTripped.ToolVersion);
        Assert.Equal(original.Game.Path, roundTripped.Game.Path);
        Assert.Equal(original.Game.Version, roundTripped.Game.Version);
        Assert.Equal(original.Renderer, roundTripped.Renderer);
        Assert.Equal(original.ModRoots, roundTripped.ModRoots);
        Assert.Equal(original.Mods.Count, roundTripped.Mods.Count);
        for (var i = 0; i < original.Mods.Count; i++)
        {
            Assert.Equal(original.Mods[i], roundTripped.Mods[i]);
        }

        Assert.Equal(original.SelectedPlugins, roundTripped.SelectedPlugins);
        Assert.Equal(original.Stages.Count, roundTripped.Stages.Count);
        for (var i = 0; i < original.Stages.Count; i++)
        {
            Assert.Equal(original.Stages[i].Id, roundTripped.Stages[i].Id);
            Assert.Equal(original.Stages[i].Name, roundTripped.Stages[i].Name);
            Assert.Equal(original.Stages[i].Description, roundTripped.Stages[i].Description);
            Assert.Equal(original.Stages[i].Status, roundTripped.Stages[i].Status);
            Assert.Equal(original.Stages[i].Inputs, roundTripped.Stages[i].Inputs);
            Assert.Equal(original.Stages[i].Outputs, roundTripped.Stages[i].Outputs);
            Assert.Equal(original.Stages[i].Command, roundTripped.Stages[i].Command);
            Assert.Equal(original.Stages[i].ScriptHint, roundTripped.Stages[i].ScriptHint);
        }

        Assert.Equal(original.Warnings, roundTripped.Warnings);
        Assert.Equal(original.Errors, roundTripped.Errors);
        Assert.Equal(original.OutputDir, roundTripped.OutputDir);

        // Re-serializing must be byte-for-byte stable.
        Assert.Equal(json, PackagingJson.Serialize(roundTripped));
    }

    [Fact]
    public void ModBakeManifest_RoundTrips()
    {
        var original = new ModBakeManifest
        {
            SchemaVersion = 1,
            Mods =
            [
                new BakedMod
                {
                    UniqueId = "Example.Mod",
                    Name = "Example Mod",
                    Version = "1.2.3",
                    EntryDll = "Mods/ExampleMod/ExampleMod.dll",
                    EntryDllSha256 = new string('a', 64),
                    OrderIndex = 0,
                    Flags = ["aot", "harmony"],
                    ContentPack = false,
                    ContentPacks =
                    [
                        new BakedContentPack
                        {
                            UniqueId = "Example.Mod.Content",
                            Name = "Example Content",
                            Version = "1.0.0",
                            ForUniqueId = "Pathoschild.ContentPatcher",
                        },
                    ],
                },
                new BakedMod
                {
                    UniqueId = "Example.Pack",
                    Name = "Pack",
                    Version = "1.0.0",
                    OrderIndex = 1,
                    ContentPack = true,
                    ContentPackFor = "Pathoschild.ContentPatcher",
                },
            ],
        };

        var json = PackagingJson.Serialize(original);
        var roundTripped = PackagingJson.Deserialize<ModBakeManifest>(json);

        Assert.Contains("\"uniqueId\": \"Example.Mod\"", json, StringComparison.Ordinal);
        Assert.Contains("\"entryDllSha256\":", json, StringComparison.Ordinal);
        Assert.Contains("\"orderIndex\": 0", json, StringComparison.Ordinal);
        Assert.Contains("\"contentPacks\": [", json, StringComparison.Ordinal);
        Assert.Equal(2, roundTripped.Mods.Count);
        Assert.Equal(original.Mods[0].UniqueId, roundTripped.Mods[0].UniqueId);
        Assert.Equal(original.Mods[0].EntryDllSha256, roundTripped.Mods[0].EntryDllSha256);
        Assert.Equal(original.Mods[0].Flags, roundTripped.Mods[0].Flags);
        Assert.Equal(original.Mods[0].ContentPacks, roundTripped.Mods[0].ContentPacks);
        Assert.Equal(original.Mods[1].ContentPack, roundTripped.Mods[1].ContentPack);
        Assert.Equal(original.Mods[1].ContentPackFor, roundTripped.Mods[1].ContentPackFor);
    }

    [Fact]
    public void VersionMetadata_RoundTrips()
    {
        var original = new VersionMetadata
        {
            ToolVersion = "0.1.0",
            GameVersion = "1.6.15.13",
            Renderer = Renderer.OpenGl,
            MonoVersion = "mono-nx-test",
            SmapiVersion = "4.5.2",
            BuildTimestamp = new DateTimeOffset(2026, 12, 19, 8, 0, 0, TimeSpan.Zero),
            PlanHash = new string('b', 64),
        };

        var json = PackagingJson.Serialize(original);
        var roundTripped = PackagingJson.Deserialize<VersionMetadata>(json);

        Assert.Contains("\"renderer\": \"opengl\"", json, StringComparison.Ordinal);
        Assert.Contains("\"gameVersion\": \"1.6.15.13\"", json, StringComparison.Ordinal);
        Assert.Contains("\"toolVersion\": \"0.1.0\"", json, StringComparison.Ordinal);
        Assert.Contains("\"buildTimestamp\": \"2026-12-19T08:00:00+00:00\"", json, StringComparison.Ordinal);
        Assert.Equal(original.ToolVersion, roundTripped.ToolVersion);
        Assert.Equal(original.GameVersion, roundTripped.GameVersion);
        Assert.Equal(original.Renderer, roundTripped.Renderer);
        Assert.Equal(original.MonoVersion, roundTripped.MonoVersion);
        Assert.Equal(original.SmapiVersion, roundTripped.SmapiVersion);
        Assert.Equal(original.BuildTimestamp, roundTripped.BuildTimestamp);
        Assert.Equal(original.PlanHash, roundTripped.PlanHash);
    }

    [Fact]
    public void DeserializeModManifests_AcceptsArrayAndObjectForms()
    {
        const string arrayJson = """
            [
              { "id": "Mod.A", "name": "A", "version": "1.0.0", "dll": "Mods/A/A.dll", "contentPack": false },
              { "id": "Mod.B", "name": "B", "version": "2.0.0", "contentPack": true }
            ]
            """;
        const string objectJson = """
            {
              "mods": [
                { "id": "Mod.A", "name": "A", "version": "1.0.0", "dll": "Mods/A/A.dll", "contentPack": false },
                { "id": "Mod.B", "name": "B", "version": "2.0.0", "contentPack": true }
              ]
            }
            """;

        var fromArray = PackagingJson.DeserializeModManifests(arrayJson);
        var fromObject = PackagingJson.DeserializeModManifests(objectJson);

        Assert.Equal(2, fromArray.Count);
        Assert.Equal(2, fromObject.Count);
        Assert.Equal("Mod.A", fromArray[0].Id);
        Assert.Equal("Mods/A/A.dll", fromArray[0].Dll);
        Assert.Equal("Mod.B", fromObject[1].Id);
        Assert.True(fromObject[1].ContentPack);
    }

    [Fact]
    public void RendererNames_AreCanonical()
    {
        Assert.Equal("vulkan", RendererNames.ToWire(Renderer.Vulkan));
        Assert.Equal("opengl", RendererNames.ToWire(Renderer.OpenGl));
        Assert.True(RendererNames.TryParse("vulkan", out var vulkan));
        Assert.Equal(Renderer.Vulkan, vulkan);
        Assert.True(RendererNames.TryParse("OpenGL", out var openGl));
        Assert.Equal(Renderer.OpenGl, openGl);
        Assert.False(RendererNames.TryParse("directx", out _));
    }
}
