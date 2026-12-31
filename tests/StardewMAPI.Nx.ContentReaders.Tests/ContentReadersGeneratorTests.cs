using System.Text;
using StardewMAPI.Nx.ContentReaders.Internal;
using StardewMAPI.Nx.Xnb;
using Xunit;
using static StardewMAPI.Nx.ContentReaders.Tests.ReaderStringFixtures;

namespace StardewMAPI.Nx.ContentReaders.Tests;

public sealed class ContentReadersGeneratorTests
{
    private static ContentReaderGenerationOptions CreateOptions(
        TestWorkspace workspace,
        IReadOnlyList<string> readerStrings,
        string outputRelativePath = "out",
        IReadOnlyList<string>? referencePaths = null,
        IReadOnlyList<XnbCountEntry>? textureFormats = null) => new()
        {
            ReaderStrings = readerStrings,
            MonoGameAssemblyPath = TestWorkspace.ReferenceStubsAssemblyPath,
            ReferenceAssemblyPaths = referencePaths ?? [],
            OutputDirectory = workspace.PathOf(outputRelativePath),
            TextureFormats = textureFormats,
        };

    private static readonly string[] MappedReaderStrings =
    [
        StringReaderKey,
        Int32Reader,
        Texture2DReader,
        SpriteFontReader,
        EffectReaderXna,
        EffectReaderMonoGame,
        DictionaryStringString,
        DictionaryIntList,
        ListIntArray,
        ListSeason,
        EnumSeason,
        EnumNested,
        NullableInt,
        NullableSeason,
        NullablePoint,
        ArrayInt,
        ReflectiveWedding,
        TideReader,
        BmFontReader,
    ];

    [Fact]
    public void Generate_MapsEveryReaderFamily_AndWritesSourceAndProject()
    {
        using var workspace = new TestWorkspace();

        ContentReadersGenerationResult result = ContentReadersGenerator.Generate(CreateOptions(workspace, MappedReaderStrings));

        Assert.True(result.Success);
        Assert.Empty(result.Errors);
        Assert.Empty(result.Warnings);
        Assert.NotNull(result.Report);
        Assert.NotNull(result.Source);
        Assert.NotNull(result.Project);
        Assert.True(File.Exists(result.SourcePath));
        Assert.True(File.Exists(result.ProjectPath));
        Assert.Equal(result.Source, File.ReadAllText(result.SourcePath!));
        Assert.Equal(result.Project, File.ReadAllText(result.ProjectPath!));

        ContentReadersReport report = result.Report!;
        Assert.Equal("stardewmapi-nx.content-readers/1", report.Schema);
        Assert.Equal(19, report.ReaderStringsTotal);
        Assert.Equal(18, report.ReaderTypeNamesTotal);
        Assert.Equal(2, report.PreRegisteredReaderStrings);
        Assert.Equal(17, report.RegisteredReaderStrings);
        Assert.Equal(19, report.MappedReaderStrings);
        Assert.Equal(0, report.UnmappedReaderStrings);
        Assert.Equal(18, report.MappedReaderTypeNames);
        Assert.Equal(0, report.UnmappedReaderTypeNames);
        Assert.Empty(report.Unmapped);
        Assert.Equal(5, report.KeySamples.Count);
        Assert.All(report.KeySamples, sample => Assert.Contains(sample, MappedReaderStrings));
        Assert.Equal(["ReferenceStubs"], report.ReferencedAssemblies.ToArray());

        Dictionary<string, int> strategyCounts = report.StrategyCounts.ToDictionary(entry => entry.Key, entry => entry.Count);
        Assert.Equal(2, strategyCounts["MonoGamePreRegistered"]);
        Assert.Equal(11, strategyCounts["MonoGameGenericReader"]);
        Assert.Equal(4, strategyCounts["BakedMonoGameReader"]);
        Assert.Equal(2, strategyCounts["DirectReader"]);
        Assert.Equal(0, strategyCounts["Unmapped"]);

        ContentReaderMapping Mapping(string readerString) => report.Mappings.Single(mapping => mapping.ReaderString == readerString);

        ContentReaderMapping stringReader = Mapping(StringReaderKey);
        Assert.Equal(ContentReaderStrategy.MonoGamePreRegistered, stringReader.Strategy);
        Assert.Null(stringReader.CreationExpression);
        Assert.Equal("Microsoft.Xna.Framework.Content.StringReader", stringReader.ReaderTypeName);

        ContentReaderMapping texture = Mapping(Texture2DReader);
        Assert.Equal(ContentReaderStrategy.BakedMonoGameReader, texture.Strategy);
        Assert.Equal("new global::StardewMAPI.Nx.ContentReaders.Generated.BakedTexture2DReader()", texture.CreationExpression);
        Assert.Equal("Microsoft.Xna.Framework.Content.Texture2DReader", texture.ReaderTypeName);

        Assert.Equal("new global::StardewMAPI.Nx.ContentReaders.Generated.BakedSpriteFontReader()", Mapping(SpriteFontReader).CreationExpression);
        Assert.Equal("new global::StardewMAPI.Nx.ContentReaders.Generated.BakedEffectReader()", Mapping(EffectReaderXna).CreationExpression);
        Assert.Equal("new global::StardewMAPI.Nx.ContentReaders.Generated.BakedEffectReader()", Mapping(EffectReaderMonoGame).CreationExpression);

        ContentReaderMapping dictionary = Mapping(DictionaryStringString);
        Assert.Equal(ContentReaderStrategy.MonoGameGenericReader, dictionary.Strategy);
        Assert.Equal("new global::Microsoft.Xna.Framework.Content.DictionaryReader<string, string>()", dictionary.CreationExpression);
        Assert.Equal(["string", "string"], dictionary.TypeArguments.ToArray());

        Assert.Equal(
            "new global::Microsoft.Xna.Framework.Content.DictionaryReader<int, global::System.Collections.Generic.List<string>>()",
            Mapping(DictionaryIntList).CreationExpression);
        Assert.Equal("new global::Microsoft.Xna.Framework.Content.ListReader<int[]>()", Mapping(ListIntArray).CreationExpression);
        Assert.Equal("new global::Microsoft.Xna.Framework.Content.ListReader<global::StardewValley.Season>()", Mapping(ListSeason).CreationExpression);
        Assert.Equal("new global::Microsoft.Xna.Framework.Content.EnumReader<global::StardewValley.Season>()", Mapping(EnumSeason).CreationExpression);
        Assert.Equal(
            "new global::Microsoft.Xna.Framework.Content.EnumReader<global::StardewValley.GameData.QuantityModifier.ModificationType>()",
            Mapping(EnumNested).CreationExpression);
        Assert.Equal("new global::Microsoft.Xna.Framework.Content.NullableReader<int>()", Mapping(NullableInt).CreationExpression);
        Assert.Equal("new global::Microsoft.Xna.Framework.Content.NullableReader<global::StardewValley.Season>()", Mapping(NullableSeason).CreationExpression);
        Assert.Equal("new global::Microsoft.Xna.Framework.Content.NullableReader<global::Microsoft.Xna.Framework.Point>()", Mapping(NullablePoint).CreationExpression);
        Assert.Equal("new global::Microsoft.Xna.Framework.Content.ArrayReader<int>()", Mapping(ArrayInt).CreationExpression);
        Assert.Equal(
            "new global::Microsoft.Xna.Framework.Content.ReflectiveReader<global::StardewValley.GameData.WeddingData>()",
            Mapping(ReflectiveWedding).CreationExpression);
        Assert.Equal(ContentReaderStrategy.DirectReader, Mapping(TideReader).Strategy);
        Assert.Equal("new global::xTile.Pipeline.TideReader()", Mapping(TideReader).CreationExpression);
        Assert.Equal(ContentReaderStrategy.DirectReader, Mapping(BmFontReader).Strategy);
        Assert.Equal("new global::BmFont.XmlSourceReader()", Mapping(BmFontReader).CreationExpression);

        string source = result.Source!;
        Assert.Contains("public static class ContentReaderRegistration", source, StringComparison.Ordinal);
        Assert.Contains("public static void Register()", source, StringComparison.Ordinal);
        Assert.Contains("AddTypeCreator(\"" + Texture2DReader + "\", static () => new global::StardewMAPI.Nx.ContentReaders.Generated.BakedTexture2DReader());", source, StringComparison.Ordinal);
        Assert.Contains("AddTypeCreator(\"" + DictionaryStringString + "\", static () => new global::Microsoft.Xna.Framework.Content.DictionaryReader<string, string>());", source, StringComparison.Ordinal);
        Assert.Contains("AddTypeCreator(\"" + TideReader + "\", static () => new global::xTile.Pipeline.TideReader());", source, StringComparison.Ordinal);
        Assert.DoesNotContain("AddTypeCreator(\"" + StringReaderKey + "\"", source, StringComparison.Ordinal);
        Assert.Equal(17, CountOccurrences(source, "AddTypeCreator("));
        Assert.Contains("internal sealed class BakedTexture2DReader", source, StringComparison.Ordinal);
        Assert.Contains("internal sealed class BakedSpriteFontReader", source, StringComparison.Ordinal);
        Assert.Contains("internal sealed class BakedEffectReader", source, StringComparison.Ordinal);
        Assert.Contains("public static class LoadPrefetch", source, StringComparison.Ordinal);
        Assert.Contains("global::StardewMAPI.Nx.ContentReaders.LoadPrefetch.Start();", source, StringComparison.Ordinal);
        Assert.Contains("global::Microsoft.Xna.Framework.Content.XnbPrefetch.ScheduleContentLoad(", source, StringComparison.Ordinal);
        Assert.Equal(1, CountOccurrences(source, "LoadPrefetch.Start();"));
        Assert.EndsWith("}\n", source, StringComparison.Ordinal);
        Assert.DoesNotContain("\r\n", source, StringComparison.Ordinal);

        string project = result.Project!;
        Assert.Contains("<TargetFramework>net8.0</TargetFramework>", project, StringComparison.Ordinal);
        Assert.Contains("<AssemblyName>ContentReaders</AssemblyName>", project, StringComparison.Ordinal);
        Assert.Contains("<RootNamespace>StardewMAPI.Nx.ContentReaders</RootNamespace>", project, StringComparison.Ordinal);
        Assert.Contains("<Compile Include=\"GeneratedContentReaders.g.cs\" />", project, StringComparison.Ordinal);
        Assert.Contains("<Reference Include=\"ReferenceStubs\">", project, StringComparison.Ordinal);
        Assert.Contains("<TreatWarningsAsErrors>true</TreatWarningsAsErrors>", project, StringComparison.Ordinal);
        Assert.DoesNotContain("\r\n", project, StringComparison.Ordinal);
    }

    [Fact]
    public void Generate_EmitsAllTenBarePreRegisteredMonoGameKeysWithoutRegistrations()
    {
        using var workspace = new TestWorkspace();

        ContentReadersGenerationResult result = ContentReadersGenerator.Generate(CreateOptions(workspace, MonoGamePreRegisteredBareReaderStrings));

        Assert.True(result.Success);
        Assert.Empty(result.Errors);
        Assert.Empty(result.Warnings);
        ContentReadersReport report = result.Report!;
        Assert.Equal(MonoGamePreRegisteredBareReaderStrings.Length, report.ReaderStringsTotal);
        Assert.Equal(MonoGamePreRegisteredBareReaderStrings.Length, report.PreRegisteredReaderStrings);
        Assert.Equal(0, report.RegisteredReaderStrings);
        Assert.Equal(MonoGamePreRegisteredBareReaderStrings.Length, report.MappedReaderStrings);
        Assert.Equal(0, report.UnmappedReaderStrings);
        Assert.All(report.Mappings, mapping => Assert.Equal(ContentReaderStrategy.MonoGamePreRegistered, mapping.Strategy));
        Assert.Equal(0, CountOccurrences(result.Source!, "AddTypeCreator("));
        Assert.Contains("// No reader strings required a generated registration.", result.Source!, StringComparison.Ordinal);
        Assert.DoesNotContain("BakedTexture2DReader", result.Source!, StringComparison.Ordinal);
        Assert.DoesNotContain("BakedSpriteFontReader", result.Source!, StringComparison.Ordinal);
        Assert.DoesNotContain("BakedEffectReader", result.Source!, StringComparison.Ordinal);
    }

    [Fact]
    public void Generate_ExactKeysFromSourceCoverEveryReaderString_ReplicatingTypeCreatorsLookup()
    {
        using var workspace = new TestWorkspace();
        string[] readerStrings = [.. MonoGamePreRegisteredBareReaderStrings, .. MappedReaderStrings.Where(static s => s is not (StringReaderKey or Int32Reader))];

        ContentReadersGenerationResult result = ContentReadersGenerator.Generate(CreateOptions(workspace, readerStrings));

        Assert.True(result.Success);
        // MonoGame's ContentTypeReaderManager.LoadAssetReaders does typeCreators.TryGetValue(originalReaderTypeString, out readerFunc)
        // with the exact reader string as key; AddTypeCreator stores typeString verbatim.
        var typeCreators = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (string key in ExtractAddTypeCreatorKeys(result.Source!))
        {
            Assert.True(typeCreators.TryAdd(key, 1), $"Duplicate AddTypeCreator key: {key}");
        }

        var monoGamePreRegistered = new HashSet<string>(MonoGamePreRegisteredBareReaderStrings, StringComparer.Ordinal);
        foreach (string readerString in readerStrings)
        {
            Assert.True(
                typeCreators.ContainsKey(readerString) || monoGamePreRegistered.Contains(readerString),
                $"No creator would be found for exact reader string: {readerString}");
        }

        Assert.All(typeCreators.Keys, key => Assert.Contains(key, readerStrings));
        Assert.Equal(readerStrings.Length - MonoGamePreRegisteredBareReaderStrings.Length, typeCreators.Count);
    }

    [Fact]
    public void Generate_UnsupportedReaderStrings_AreWarningsLeftToReflectionFallback()
    {
        using var workspace = new TestWorkspace();
        string[] readerStrings =
        [
            SoundEffectReader,
            "Fixture.ReaderWithoutDefaultConstructor",
            "Fixture.InternalReader",
            "Fixture.NotAReader",
            "Missing.Namespace.Reader",
            "Not a [valid",
            ReflectiveReader(Type("StardewValley.GameData.NoDefaultCtorData", GameData)),
            ReflectiveReader(Type("StardewValley.GameData.StructData", GameData)),
            ReflectiveReader(SeasonType),
            EnumReader(WeddingDataType),
            NullableReader(WeddingDataType),
            NullableReader(Type("System.Int32[]", MsCorlib)),
            ListReader(Type("StardewValley.GameData.MissingType", GameData)),
            Generic("Microsoft.Xna.Framework.Content.DictionaryReader`2", StringType),
        ];

        ContentReadersGenerationResult result = ContentReadersGenerator.Generate(CreateOptions(workspace, readerStrings));

        Assert.True(result.Success);
        Assert.Empty(result.Errors);
        Assert.NotNull(result.Report);
        ContentReadersReport report = result.Report!;
        Assert.Equal(readerStrings.Length, report.ReaderStringsTotal);
        Assert.Equal(0, report.RegisteredReaderStrings);
        Assert.Equal(0, report.MappedReaderStrings);
        Assert.Equal(readerStrings.Length, report.UnmappedReaderStrings);
        Assert.Equal(readerStrings.Length, report.Unmapped.Count);
        Assert.Equal(readerStrings.Length, report.Warnings.Count);
        Assert.Equal(readerStrings.Length, report.UnmappedReaderTypeNames);
        Assert.All(report.Unmapped, mapping =>
        {
            Assert.Equal(ContentReaderStrategy.Unmapped, mapping.Strategy);
            Assert.Null(mapping.CreationExpression);
            Assert.False(string.IsNullOrWhiteSpace(mapping.Reason));
        });
        Assert.Contains(report.Unmapped, mapping => mapping.ReaderString == SoundEffectReader && mapping.Reason!.Contains("internal in MonoGame 3.8.6.1", StringComparison.Ordinal));
        Assert.Contains(report.Unmapped, mapping => mapping.ReaderString == "Fixture.ReaderWithoutDefaultConstructor" && mapping.Reason!.Contains("no public parameterless constructor", StringComparison.Ordinal));
        Assert.Contains(report.Unmapped, mapping => mapping.ReaderString == "Fixture.InternalReader" && mapping.Reason!.Contains("not public", StringComparison.Ordinal));
        Assert.Contains(report.Unmapped, mapping => mapping.ReaderString == "Fixture.NotAReader" && mapping.Reason!.Contains("does not derive from ContentTypeReader", StringComparison.Ordinal));
        Assert.Contains(report.Unmapped, mapping => mapping.ReaderString == "Missing.Namespace.Reader" && mapping.Reason!.Contains("was not found in the reference assemblies", StringComparison.Ordinal));
        Assert.Contains(report.Unmapped, mapping => mapping.ReaderString.StartsWith("Microsoft.Xna.Framework.Content.ReflectiveReader`1", StringComparison.Ordinal) && mapping.Reason!.Contains("no parameterless constructor", StringComparison.Ordinal));
        Assert.Contains(report.Unmapped, mapping => mapping.Reason!.Contains("is a value type; ReflectiveReader requires a class", StringComparison.Ordinal));
        Assert.Contains(report.Unmapped, mapping => mapping.Reason!.Contains("is not an enum type", StringComparison.Ordinal));
        Assert.Contains(report.Unmapped, mapping => mapping.Reason!.Contains("is not a value type", StringComparison.Ordinal));
        Assert.Contains(report.Unmapped, mapping => mapping.Reason!.Contains("is not a non-nullable value type", StringComparison.Ordinal));
        Assert.Contains(report.Unmapped, mapping => mapping.Reason!.Contains("declares 2 generic parameter(s) but provides 1 argument(s)", StringComparison.Ordinal));
        Assert.All(report.Warnings, warning => Assert.Contains("Unmapped XNB reader string", warning, StringComparison.Ordinal));
        Assert.Equal(0, CountOccurrences(result.Source!, "AddTypeCreator("));
        Assert.True(File.Exists(result.ProjectPath));
    }

    [Fact]
    public void Generate_TextureFormats_ColorAndDxtAreSupported_OthersWarn()
    {
        using var workspace = new TestWorkspace();
        IReadOnlyList<XnbCountEntry> supported = [new XnbCountEntry("Color", 10), new XnbCountEntry("Dxt1", 2), new XnbCountEntry("Dxt3", 23), new XnbCountEntry("Dxt5", 1)];

        ContentReadersGenerationResult withDxt = ContentReadersGenerator.Generate(CreateOptions(workspace, [Texture2DReader], textureFormats: supported));
        Assert.True(withDxt.Success);
        Assert.Empty(withDxt.Warnings);
        Assert.Contains("BakedDxt.DecompressDxt1", withDxt.Source!, StringComparison.Ordinal);
        Assert.Contains("BakedDxt.DecompressDxt3", withDxt.Source!, StringComparison.Ordinal);
        Assert.Contains("BakedDxt.DecompressDxt5", withDxt.Source!, StringComparison.Ordinal);
        Assert.Contains("SurfaceFormat.Color, Dxt1, Dxt3 and Dxt5", withDxt.Source!, StringComparison.Ordinal);

        IReadOnlyList<XnbCountEntry> unsupported = [new XnbCountEntry("Color", 10), new XnbCountEntry("Bgra4444", 2)];
        ContentReadersGenerationResult withUnsupported = ContentReadersGenerator.Generate(
            CreateOptions(workspace, [Texture2DReader], outputRelativePath: "out-unsupported", textureFormats: unsupported));
        Assert.True(withUnsupported.Success);
        Assert.Contains(withUnsupported.Warnings, warning => warning.Contains("BakedTexture2DReader does not decode", StringComparison.Ordinal));
        Assert.Contains(withUnsupported.Report!.Warnings, warning => warning.Contains("Bgra4444 (2)", StringComparison.Ordinal));

        ContentReadersGenerationResult colorOnly = ContentReadersGenerator.Generate(
            CreateOptions(workspace, [Texture2DReader], outputRelativePath: "out-color", textureFormats: [new XnbCountEntry("Color", 10)]));
        Assert.True(colorOnly.Success);
        Assert.Empty(colorOnly.Warnings);
    }

    [Fact]
    public void Generate_AdditionalReferenceAssemblies_AreIncludedInProjectReferences()
    {
        using var workspace = new TestWorkspace();
        string gameData = workspace.CopyFile(TestWorkspace.ReferenceStubsAssemblyPath, "refs/StardewValley.GameData.dll");
        string xTile = workspace.CopyFile(TestWorkspace.ReferenceStubsAssemblyPath, "refs/xTile.dll");
        string monoGame = workspace.CopyFile(TestWorkspace.ReferenceStubsAssemblyPath, "refs/MonoGame.Framework.dll");

        var options = new ContentReaderGenerationOptions
        {
            ReaderStrings = [Texture2DReader, TideReader],
            MonoGameAssemblyPath = monoGame,
            ReferenceAssemblyPaths = [gameData, xTile],
            OutputDirectory = workspace.PathOf("out"),
        };

        ContentReadersGenerationResult result = ContentReadersGenerator.Generate(options);

        Assert.True(result.Success);
        Assert.Equal(["MonoGame.Framework", "StardewValley.GameData", "xTile"], result.Report!.ReferencedAssemblies.ToArray());
        Assert.Contains("<Reference Include=\"MonoGame.Framework\">", result.Project!, StringComparison.Ordinal);
        Assert.Contains("<Reference Include=\"StardewValley.GameData\">", result.Project!, StringComparison.Ordinal);
        Assert.Contains("<Reference Include=\"xTile\">", result.Project!, StringComparison.Ordinal);
        Assert.Contains("<Private>false</Private>", result.Project!, StringComparison.Ordinal);
    }

    [Fact]
    public void Generate_IsDeterministic_ForSameInputs()
    {
        using var workspace = new TestWorkspace();
        ContentReadersGenerationResult first = ContentReadersGenerator.Generate(CreateOptions(workspace, MappedReaderStrings, "a/out"));
        ContentReadersGenerationResult second = ContentReadersGenerator.Generate(CreateOptions(workspace, MappedReaderStrings, "b/out"));
        ContentReadersGenerationResult again = ContentReadersGenerator.Generate(CreateOptions(workspace, MappedReaderStrings, "a/out"));

        Assert.True(first.Success);
        Assert.True(second.Success);
        Assert.True(again.Success);
        Assert.Equal(first.Source, second.Source);
        Assert.Equal(first.Source, again.Source);
        Assert.Equal(first.Project, second.Project);
        Assert.Equal(first.Source, File.ReadAllText(first.SourcePath!));
    }

    [Fact]
    public void Generate_InvalidInputs_ReportErrorsWithoutWritingFiles()
    {
        using var workspace = new TestWorkspace();

        ContentReadersGenerationResult empty = ContentReadersGenerator.Generate(CreateOptions(workspace, [], "empty"));
        Assert.False(empty.Success);
        Assert.Contains(empty.Errors, error => error.Contains("At least one XNB reader string is required", StringComparison.Ordinal));
        Assert.Null(empty.Report);
        Assert.Null(empty.Source);
        Assert.False(Directory.Exists(workspace.PathOf("empty")));

        var missingDll = new ContentReaderGenerationOptions
        {
            ReaderStrings = [StringReaderKey],
            MonoGameAssemblyPath = workspace.PathOf("missing/MonoGame.Framework.dll"),
            OutputDirectory = workspace.PathOf("missing-dll"),
        };
        ContentReadersGenerationResult missing = ContentReadersGenerator.Generate(missingDll);
        Assert.False(missing.Success);
        Assert.Contains(missing.Errors, error => error.Contains("MonoGame assembly not found", StringComparison.Ordinal));
        Assert.False(Directory.Exists(workspace.PathOf("missing-dll")));

        var badTfm = CreateOptions(workspace, [StringReaderKey], "bad-tfm") with { TargetFramework = "net 8.0!" };
        ContentReadersGenerationResult tfmResult = ContentReadersGenerator.Generate(badTfm);
        Assert.False(tfmResult.Success);
        Assert.Contains(tfmResult.Errors, error => error.Contains("Invalid target framework token", StringComparison.Ordinal));

        var badNamespace = CreateOptions(workspace, [StringReaderKey], "bad-ns") with { Namespace = "1bad.namespace" };
        ContentReadersGenerationResult namespaceResult = ContentReadersGenerator.Generate(badNamespace);
        Assert.False(namespaceResult.Success);
        Assert.Contains(namespaceResult.Errors, error => error.Contains("Invalid namespace", StringComparison.Ordinal));

        var missingReference = CreateOptions(workspace, [StringReaderKey], "bad-ref", [workspace.PathOf("missing/xTile.dll")]);
        ContentReadersGenerationResult referenceResult = ContentReadersGenerator.Generate(missingReference);
        Assert.False(referenceResult.Success);
        Assert.Contains(referenceResult.Errors, error => error.Contains("Reference assembly not found", StringComparison.Ordinal));
    }

    [Fact]
    public void Generate_CustomNamespace_FlowsIntoSourceAndBakedReaderReferences()
    {
        using var workspace = new TestWorkspace();
        ContentReadersGenerationResult result = ContentReadersGenerator.Generate(
            CreateOptions(workspace, [Texture2DReader, DictionaryStringString]) with { Namespace = "Custom.Baked.Content" });

        Assert.True(result.Success);
        Assert.Contains("namespace Custom.Baked.Content\n{", result.Source!, StringComparison.Ordinal);
        Assert.Contains("namespace Custom.Baked.Content.Generated\n{", result.Source!, StringComparison.Ordinal);
        Assert.Contains("new global::Custom.Baked.Content.Generated.BakedTexture2DReader()", result.Source!, StringComparison.Ordinal);
        Assert.Equal("Custom.Baked.Content", result.Report!.Namespace);
        Assert.Contains("<RootNamespace>Custom.Baked.Content</RootNamespace>", result.Project!, StringComparison.Ordinal);
    }

    [Fact]
    public void Generate_BakedReadersValidatePayloadSizes_AndPrefetchRetries()
    {
        using var workspace = new TestWorkspace();
        ContentReadersGenerationResult result = ContentReadersGenerator.Generate(
            CreateOptions(workspace, [Texture2DReader, EffectReaderXna]));

        Assert.True(result.Success);
        string source = result.Source!;
        Assert.Contains("ContentLoadException", source, StringComparison.Ordinal);
        Assert.Contains("expectedLevelBytes", source, StringComparison.Ordinal);
        Assert.Contains("does not match the expected", source, StringComparison.Ordinal);
        Assert.Contains("exceeds the supported limit", source, StringComparison.Ordinal);
        Assert.Contains("truncated level", source, StringComparison.Ordinal);
        Assert.Contains("truncated effect payload", source, StringComparison.Ordinal);
        Assert.Contains("attempt < 12000", source, StringComparison.Ordinal);
        Assert.Contains("catch (global::System.InvalidOperationException)", source, StringComparison.Ordinal);
    }

    [Fact]
    public void Generate_BakedTextureReader_BoundsDecodedAllocationBeforeReadingLevels()
    {
        using var workspace = new TestWorkspace();
        ContentReadersGenerationResult result = ContentReadersGenerator.Generate(
            CreateOptions(workspace, [Texture2DReader]));

        Assert.True(result.Success);
        string source = result.Source!;
        Assert.Contains("MaxDimension = 4096", source, StringComparison.Ordinal);
        Assert.Contains("MaxDecodedBytes = 64L * 1024 * 1024", source, StringComparison.Ordinal);
        Assert.Contains("BakedTexture2DReader decoded texture size", source, StringComparison.Ordinal);
        Assert.Contains("AllocateDecodedBuffer(width, height)", source, StringComparison.Ordinal);
        Assert.DoesNotContain("new byte[width * height * 4]", source, StringComparison.Ordinal);
        int decodedLimitCheck = source.IndexOf("BakedTexture2DReader decoded texture size", StringComparison.Ordinal);
        int levelDataAllocation = source.IndexOf("byte[] levelData = new byte[levelDataSizeInBytes]", StringComparison.Ordinal);
        Assert.True(decodedLimitCheck >= 0 && levelDataAllocation > decodedLimitCheck,
            "The decoded texture budget must be enforced before any per-level payload is allocated or read.");
    }

    [Fact]
    public void Generate_DoesNotThrowOnMalformedReaderStrings()
    {
        using var workspace = new TestWorkspace();
        string[] readerStrings = ["", "   ", "\"quoted\"\\key\n", "Name`1[[Broken", "x".PadRight(5000, 'y')];

        ContentReadersGenerationResult result = ContentReadersGenerator.Generate(CreateOptions(workspace, readerStrings));

        Assert.True(result.Success);
        Assert.Equal(3, result.Report!.ReaderStringsTotal);
        Assert.Equal(3, result.Report.UnmappedReaderStrings);
        Assert.DoesNotContain("AddTypeCreator(\"\"", result.Source!, StringComparison.Ordinal);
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

    private static IReadOnlyList<string> ExtractAddTypeCreatorKeys(string source)
    {
        const string marker = "ContentTypeReaderManager.AddTypeCreator(";
        var keys = new List<string>();
        int index = 0;
        while ((index = source.IndexOf(marker, index, StringComparison.Ordinal)) >= 0)
        {
            int position = index + marker.Length;
            Assert.Equal('"', source[position]);
            position++;
            var builder = new StringBuilder();
            while (source[position] != '"')
            {
                if (source[position] == '\\')
                {
                    position++;
                    char escaped = source[position];
                    builder.Append(escaped switch
                    {
                        '\\' => '\\',
                        '"' => '"',
                        'r' => '\r',
                        'n' => '\n',
                        't' => '\t',
                        _ => throw new InvalidOperationException($"Unexpected escape '\\{escaped}' in generated key."),
                    });
                }
                else
                {
                    builder.Append(source[position]);
                }

                position++;
            }

            keys.Add(builder.ToString());
            index = position;
        }

        return keys;
    }
}
