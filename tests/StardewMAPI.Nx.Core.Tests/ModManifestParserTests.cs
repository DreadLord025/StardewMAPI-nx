using Xunit;

namespace StardewMAPI.Nx.Core.Tests;

public class ModManifestParserTests
{
    [Fact]
    public void Parse_FullSourceManifest_WithCommentsTrailingCommasAndCasingVariants()
    {
        const string json = """
            {
              // line comment
              "name": "Farm Helper",
              "author": "Tester",
              "version": "1.2.3-beta.1+build.5",
              "description": "Helps around the farm",
              "uniqueid": "Tester.FarmHelper",
              "entrydll": "FarmHelper.dll",
              "minimumApiVersion": "4.0.0",
              "minimumGameVersion": "1.6.0",
              "dependencies": [
                { "uniqueID": "Pathoschild.ContentPatcher", "minimumVersion": "2.0.0" },
                { "UniqueID": "Tester.Optional", "IsRequired": false, "custom": 7 },
              ],
              "updateKeys": ["Nexus:1234", "GitHub:tester/farm"],
              "customField": { "nested": true },
            }
            """;

        var result = ModManifestParser.Parse(json);

        Assert.True(result.Success);
        Assert.Empty(result.Errors);
        Assert.Empty(result.Warnings);

        var manifest = Assert.IsType<ModManifest>(result.Manifest);
        Assert.Equal("Farm Helper", manifest.Name);
        Assert.Equal("Tester", manifest.Author);
        Assert.Equal("1.2.3-beta.1+build.5", manifest.Version);
        Assert.Equal(SemanticVersion.Parse("1.2.3-beta.1+build.5"), manifest.ParsedVersion);
        Assert.Equal("Helps around the farm", manifest.Description);
        Assert.Equal("Tester.FarmHelper", manifest.UniqueID);
        Assert.Equal("FarmHelper.dll", manifest.EntryDll);
        Assert.Equal(ModKind.SourceMod, manifest.Kind);
        Assert.Equal(SemanticVersion.Parse("4.0.0"), manifest.ParsedMinimumApiVersion);
        Assert.Equal(SemanticVersion.Parse("1.6.0"), manifest.ParsedMinimumGameVersion);
        Assert.Null(manifest.ContentPackFor);

        Assert.Equal(2, manifest.Dependencies.Count);
        Assert.Equal("Pathoschild.ContentPatcher", manifest.Dependencies[0].UniqueID);
        Assert.True(manifest.Dependencies[0].IsRequired);
        Assert.Equal(SemanticVersion.Parse("2.0.0"), manifest.Dependencies[0].ParsedMinimumVersion);
        Assert.Equal("Tester.Optional", manifest.Dependencies[1].UniqueID);
        Assert.False(manifest.Dependencies[1].IsRequired);
        Assert.Equal(7, manifest.Dependencies[1].ExtraFields["custom"].GetInt32());

        Assert.Equal(["Nexus:1234", "GitHub:tester/farm"], manifest.UpdateKeys);
        Assert.True(manifest.ExtraFields.ContainsKey("customField"));
        Assert.True(manifest.ExtraFields["customField"].GetProperty("nested").GetBoolean());
    }

    [Fact]
    public void Parse_ContentPack_HasNoEntryDllAndKindContentPack()
    {
        var json = TestData.ContentPackManifest(
            "Tester.ContentPack",
            "1.4.0",
            "Pathoschild.ContentPatcher",
            "2.0.0",
            """[{ "UniqueID": "Tester.Framework", "MinimumVersion": "1.0.0" }]""");

        var result = ModManifestParser.Parse(json);

        Assert.True(result.Success);
        Assert.Empty(result.Errors);

        var manifest = Assert.IsType<ModManifest>(result.Manifest);
        Assert.Null(manifest.EntryDll);
        Assert.Equal(ModKind.ContentPack, manifest.Kind);
        var contentPackFor = Assert.IsType<ContentPackFor>(manifest.ContentPackFor);
        Assert.Equal("Pathoschild.ContentPatcher", contentPackFor.UniqueID);
        Assert.Equal(SemanticVersion.Parse("2.0.0"), contentPackFor.ParsedMinimumVersion);
        Assert.Single(manifest.Dependencies);
        Assert.Equal("Tester.Framework", manifest.Dependencies[0].UniqueID);
    }

    [Fact]
    public void Parse_MissingRequiredFields_ReturnsErrors()
    {
        var result = ModManifestParser.Parse("{}");

        Assert.False(result.Success);
        Assert.Null(result.Manifest);
        Assert.Contains(result.Errors, error => error.Contains("'Name'"));
        Assert.DoesNotContain(result.Errors, error => error.Contains("'Author'"));
        Assert.Contains(result.Errors, error => error.Contains("'Version'"));
        Assert.Contains(result.Errors, error => error.Contains("'UniqueID'"));
        Assert.Contains(result.Errors, error => error.Contains("'EntryDll'"));
        // SMAPI does not require Author (several real mods omit it).
        Assert.DoesNotContain(result.Errors, error => error.Contains("'Author'"));
    }

    [Fact]
    public void Parse_MissingAuthorAndTwoPartVersion_SucceedsLikeSmapi()
    {
        // Real-world manifest shape (VisitMountVapius / SpaceCore): no Author, MinimumApiVersion "4.1", Version "1.3".
        const string json = """
            {
              "UniqueID": "lumisteria.visitmountvapius.code",
              "Name": "VisitMountVapius",
              "Version": "1.3",
              "MinimumApiVersion": "4.1",
              "EntryDll": "VisitMountVapius.dll"
            }
            """;

        var result = ModManifestParser.Parse(json);

        Assert.True(result.Success);
        Assert.Empty(result.Errors);
        var manifest = Assert.IsType<ModManifest>(result.Manifest);
        Assert.Equal(string.Empty, manifest.Author);
        Assert.Equal(SemanticVersion.Parse("1.3.0"), manifest.ParsedVersion);
        Assert.Equal(SemanticVersion.Parse("4.1.0"), manifest.ParsedMinimumApiVersion);
    }

    [Fact]
    public void Parse_TwoPartVersionAndDependencyMinimumVersion_MatchesBiggerBackpackShape()
    {
        const string json = """
            {
              "Name": "Bigger Backpack",
              "Author": "spacechase0",
              "Version": "7.3",
              "UniqueID": "spacechase0.BiggerBackpack",
              "EntryDll": "BiggerBackpack.dll",
              "Dependencies": [
                { "UniqueID": "bcmpinc.StardewHack", "MinimumVersion": "7.1" }
              ]
            }
            """;

        var result = ModManifestParser.Parse(json);

        Assert.True(result.Success);
        Assert.Empty(result.Errors);
        Assert.Empty(result.Warnings);
        var manifest = Assert.IsType<ModManifest>(result.Manifest);
        Assert.Equal("7.3", manifest.Version);
        Assert.Equal(SemanticVersion.Parse("7.3.0"), manifest.ParsedVersion);
        Assert.Equal(SemanticVersion.Parse("7.1.0"), manifest.Dependencies[0].ParsedMinimumVersion);
    }

    [Fact]
    public void Parse_TwoPartMinimumApiVersion_MatchesSpaceCoreShape()
    {
        const string json = """
            {
              "UniqueID": "spacechase0.SpaceCore",
              "Name": "SpaceCore",
              "Author": "kittycatcasey",
              "Version": "1.28.4",
              "MinimumApiVersion": "4.1",
              "MinimumGameVersion": "1.6.14",
              "EntryDll": "SpaceCore.dll"
            }
            """;

        var result = ModManifestParser.Parse(json);

        Assert.True(result.Success);
        Assert.Empty(result.Warnings);
        var manifest = Assert.IsType<ModManifest>(result.Manifest);
        Assert.Equal("4.1", manifest.MinimumApiVersion);
        Assert.Equal(SemanticVersion.Parse("4.1.0"), manifest.ParsedMinimumApiVersion);
        Assert.Equal(SemanticVersion.Parse("1.6.14"), manifest.ParsedMinimumGameVersion);
    }

    [Fact]
    public void Parse_MissingAuthor_MatchesVisitMountVapiusShape()
    {
        const string json = """
            {
              "UniqueID": "lumisteria.visitmountvapius.code",
              "Name": "VisitMountVapius",
              "Version": "1.3.4",
              "MinimumApiVersion": "4.0.0",
              "MinimumGameVersion": "1.6.4",
              "EntryDll": "VisitMountVapius.dll"
            }
            """;

        var result = ModManifestParser.Parse(json);

        Assert.True(result.Success);
        Assert.Empty(result.Errors);
        Assert.Empty(result.Warnings);
        var manifest = Assert.IsType<ModManifest>(result.Manifest);
        Assert.Equal(string.Empty, manifest.Author);
        Assert.Equal(ModKind.SourceMod, manifest.Kind);
    }

    [Fact]
    public void Parse_TwoPartContentPackVersions_MatchPackShapes()
    {
        const string packJson = """
            {
              "Name": "Aquatic Sea Fish",
              "Author": "Example",
              "Version": "1.1",
              "UniqueID": "example.AquaticSeaFish",
              "ContentPackFor": { "UniqueID": "Pathoschild.ContentPatcher" }
            }
            """;
        var packResult = ModManifestParser.Parse(packJson);
        Assert.True(packResult.Success);
        Assert.Empty(packResult.Warnings);
        var pack = Assert.IsType<ModManifest>(packResult.Manifest);
        Assert.Equal(ModKind.ContentPack, pack.Kind);
        Assert.Equal(SemanticVersion.Parse("1.1.0"), pack.ParsedVersion);

        const string ftmJson = """
            {
              "Name": "Frontier Farm Forage Locations",
              "Author": "FlashShifter",
              "Version": "1.15.11",
              "UniqueID": "FlashShifter.FrontierFarmFTM",
              "ContentPackFor": {
                "UniqueID": "Esca.FarmTypeManager",
                "MinimumVersion": "1.19"
              }
            }
            """;
        var ftmResult = ModManifestParser.Parse(ftmJson);
        Assert.True(ftmResult.Success);
        Assert.Empty(ftmResult.Warnings);
        var ftm = Assert.IsType<ModManifest>(ftmResult.Manifest);
        Assert.Equal(SemanticVersion.Parse("1.19.0"), ftm.ContentPackFor!.ParsedMinimumVersion);
    }

    [Fact]
    public void Parse_InvalidJson_ReturnsError()
    {
        var result = ModManifestParser.Parse("{ not json", "manifest.json");

        Assert.False(result.Success);
        Assert.Null(result.Manifest);
        Assert.Contains(result.Errors, error => error.Contains("Invalid manifest JSON"));
        Assert.Contains(result.Errors, error => error.Contains("manifest.json"));
    }

    [Fact]
    public void Parse_NonObjectJson_ReturnsError()
    {
        var result = ModManifestParser.Parse("[]");

        Assert.False(result.Success);
        Assert.Null(result.Manifest);
        Assert.Contains(result.Errors, error => error.Contains("JSON object"));
    }

    [Fact]
    public void Parse_InvalidVersion_ReturnsError()
    {
        var json = TestData.SourceManifest("Tests.BadVersion", version: "not-a-version");

        var result = ModManifestParser.Parse(json);

        Assert.False(result.Success);
        Assert.Null(result.Manifest);
        Assert.Contains(result.Errors, error => error.Contains("'Version'") && error.Contains("semantic version"));
    }

    [Fact]
    public void Parse_FourPartVersion_SucceedsWithWarning()
    {
        var json = TestData.SourceManifest("Tests.FourPart", version: "1.2.3.4");

        var result = ModManifestParser.Parse(json);

        Assert.True(result.Success);
        var manifest = Assert.IsType<ModManifest>(result.Manifest);
        Assert.Equal(4, manifest.ParsedVersion.Revision);
        Assert.Contains(result.Warnings, warning => warning.Contains("4 numeric parts"));
    }

    [Fact]
    public void Parse_InvalidDependencies_ReturnErrors()
    {
        const string json = """
            {
              "Name": "Bad Deps",
              "Author": "Tester",
              "Version": "1.0.0",
              "UniqueID": "Tests.BadDeps",
              "EntryDll": "Mod.dll",
              "Dependencies": [
                { "MinimumVersion": "1.0.0" },
                { "UniqueID": "Tests.Other", "MinimumVersion": "abc" }
              ]
            }
            """;

        var result = ModManifestParser.Parse(json);

        Assert.False(result.Success);
        Assert.Null(result.Manifest);
        Assert.Contains(result.Errors, error => error.Contains("Dependencies[0].UniqueID"));
        Assert.Contains(result.Errors, error => error.Contains("Dependencies[1].MinimumVersion"));
    }

    [Fact]
    public void Parse_NeitherEntryDllNorContentPackFor_ReturnsError()
    {
        const string json = """
            {
              "Name": "No Kind",
              "Author": "Tester",
              "Version": "1.0.0",
              "UniqueID": "Tests.NoKind"
            }
            """;

        var result = ModManifestParser.Parse(json);

        Assert.False(result.Success);
        Assert.Contains(result.Errors, error => error.Contains("must specify either 'EntryDll'"));
    }

    [Fact]
    public void Parse_BothEntryDllAndContentPackFor_ReturnsError()
    {
        const string json = """
            {
              "Name": "Both",
              "Author": "Tester",
              "Version": "1.0.0",
              "UniqueID": "Tests.Both",
              "EntryDll": "Mod.dll",
              "ContentPackFor": { "UniqueID": "Pathoschild.ContentPatcher" }
            }
            """;

        var result = ModManifestParser.Parse(json);

        Assert.False(result.Success);
        Assert.Contains(result.Errors, error => error.Contains("cannot specify both 'EntryDll' and 'ContentPackFor'"));
    }

    [Theory]
    [InlineData("Tests.Bad Id")]
    [InlineData("Tests.Bad,Id")]
    public void Parse_InvalidUniqueIdCharacters_ReturnsError(string uniqueId)
    {
        var json = TestData.SourceManifest(uniqueId);

        var result = ModManifestParser.Parse(json);

        Assert.False(result.Success);
        Assert.Contains(result.Errors, error => error.Contains("whitespace or commas"));
    }

    [Theory]
    [InlineData("Bad:Id")]
    [InlineData("Bad/Id")]
    [InlineData("Bad!Id")]
    public void Parse_NonSlugUniqueId_ReturnsError(string uniqueId)
    {
        var json = TestData.SourceManifest(uniqueId);

        var result = ModManifestParser.Parse(json);

        Assert.False(result.Success);
        Assert.Contains(result.Errors, error => error.Contains("IDs must only contain letters"));
    }

    [Theory]
    [InlineData("0.0.0")]
    [InlineData("0.0")]
    public void Parse_ZeroVersion_ReturnsErrorLikeSmapiValidator(string version)
    {
        var json = TestData.SourceManifest("Tests.ZeroVersion", version: version);

        var result = ModManifestParser.Parse(json);

        Assert.False(result.Success);
        Assert.Contains(result.Errors, error => error.Contains("'Version'") && error.Contains("0.0.0"));
    }

    [Fact]
    public void Parse_EntryDllWithDirectorySeparator_ReturnsErrorLikeSmapiValidator()
    {
        var json = TestData.SourceManifest("Tests.NestedDll", entryDll: "bin/Mod.dll");

        var result = ModManifestParser.Parse(json);

        Assert.False(result.Success);
        Assert.Contains(result.Errors, error => error.Contains("'EntryDll'") && error.Contains("file name"));
    }

    [Fact]
    public void Parse_DuplicateDependency_Warns()
    {
        const string json = """
            {
              "Name": "Dup Deps",
              "Author": "Tester",
              "Version": "1.0.0",
              "UniqueID": "Tests.DupDeps",
              "EntryDll": "Mod.dll",
              "Dependencies": [
                { "UniqueID": "Tests.Lib" },
                { "UniqueID": "tests.lib" }
              ]
            }
            """;

        var result = ModManifestParser.Parse(json);

        Assert.True(result.Success);
        Assert.Contains(result.Warnings, warning => warning.Contains("listed more than once"));
    }

    [Fact]
    public void Parse_EmptyUpdateKey_WarnsAndIgnores()
    {
        const string json = """
            {
              "Name": "Keys",
              "Author": "Tester",
              "Version": "1.0.0",
              "UniqueID": "Tests.Keys",
              "EntryDll": "Mod.dll",
              "UpdateKeys": ["Nexus:1", "  "]
            }
            """;

        var result = ModManifestParser.Parse(json);

        Assert.True(result.Success);
        Assert.Contains(result.Warnings, warning => warning.Contains("UpdateKeys"));
        Assert.Equal(["Nexus:1"], result.Manifest!.UpdateKeys);
    }

    [Fact]
    public void ParseFile_MissingFile_ReturnsError()
    {
        using var temp = new TempDirectory();

        var result = ModManifestParser.ParseFile(temp.PathOf("missing.json"));

        Assert.False(result.Success);
        Assert.Contains(result.Errors, error => error.Contains("Could not read manifest"));
    }

    [Fact]
    public async Task ParseFileAsync_ParsesManifest()
    {
        using var temp = new TempDirectory();
        var path = temp.CreateFile("manifest.json", TestData.SourceManifest("Tests.Async"));

        var result = await ModManifestParser.ParseFileAsync(path);

        Assert.True(result.Success);
        Assert.Equal("Tests.Async", result.Manifest!.UniqueID);
    }

    [Fact]
    public async Task ParseFile_ManifestOverSizeLimit_IsRejectedWithoutParsing()
    {
        using var temp = new TempDirectory();
        string manifest = TestData.SourceManifest("Tests.TooBig");
        var atLimit = temp.CreateFile(
            "at-limit/manifest.json",
            manifest + new string(' ', ModManifestParser.MaxManifestBytes - manifest.Length));
        var overLimit = temp.PathOf("over-limit/manifest.json");
        temp.CreateDirectory("over-limit");
        File.WriteAllBytes(overLimit, Enumerable.Repeat((byte)' ', ModManifestParser.MaxManifestBytes + 1).ToArray());

        var syncAtLimit = ModManifestParser.ParseFile(atLimit);
        Assert.True(syncAtLimit.Success, string.Join("; ", syncAtLimit.Errors));

        var syncOver = ModManifestParser.ParseFile(overLimit);
        Assert.False(syncOver.Success);
        Assert.Contains(syncOver.Errors, error => error.Contains("exceeds", StringComparison.Ordinal) && error.Contains("manifest size limit", StringComparison.Ordinal));

        var asyncOver = await ModManifestParser.ParseFileAsync(overLimit);
        Assert.False(asyncOver.Success);
        Assert.Contains(asyncOver.Errors, error => error.Contains("exceeds", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ParseFile_ManifestIsDirectory_ReturnsError()
    {
        using var temp = new TempDirectory();
        var directory = temp.CreateDirectory("manifest.json");

        var sync = ModManifestParser.ParseFile(directory);
        var asyncResult = await ModManifestParser.ParseFileAsync(directory);

        Assert.False(sync.Success);
        Assert.False(asyncResult.Success);
        Assert.Contains(sync.Errors, error => error.Contains("Could not read manifest", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ParseFile_SymlinkManifest_IsRejectedAsReparsePoint()
    {
        using var temp = new TempDirectory();
        string target = temp.CreateFile("target.json", TestData.SourceManifest("Tests.Target"));
        string link = temp.PathOf("manifest.json");
        try
        {
            File.CreateSymbolicLink(link, target);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            // Creating symlinks requires elevated privileges or Developer Mode on Windows.
            return;
        }

        var sync = ModManifestParser.ParseFile(link);
        var asyncResult = await ModManifestParser.ParseFileAsync(link);

        Assert.False(sync.Success);
        Assert.False(asyncResult.Success);
        Assert.Contains(sync.Errors, error => error.Contains("symbolic link or reparse point", StringComparison.Ordinal));
        Assert.Contains(asyncResult.Errors, error => error.Contains("symbolic link or reparse point", StringComparison.Ordinal));
    }
}
