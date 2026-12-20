using StardewMAPI.Nx.Xnb;
using Xunit;
using static StardewMAPI.Nx.ContentReaders.Tests.ReaderStringFixtures;

namespace StardewMAPI.Nx.ContentReaders.Tests;

public sealed class ContentReadersJsonAndInputTests
{
    private const string MinimalScanReportJson = """
        {
          "ContentRoot": "C:\\scan\\Content",
          "TotalXnbFiles": 2,
          "ParsedFiles": 2,
          "TotalXnbBytes": 321,
          "TotalDecompressedPayloadBytes": 654,
          "Failures": [],
          "Platforms": [ { "Key": "w (Windows (XNA / DirectX))", "Count": 2 } ],
          "Versions": [ { "Key": "v5", "Count": 2 } ],
          "Flags": [ { "Key": "0x81 (HiDef, LZX)", "Count": 2 } ],
          "ReaderStrings": [
            { "Key": "xTile.Pipeline.TideReader, xTile", "Count": 1 },
            { "Key": "Microsoft.Xna.Framework.Content.StringReader", "Count": 3 }
          ],
          "ReaderTypeNames": [],
          "PrimaryReaderStrings": [],
          "PrimaryReaderTypeNames": [],
          "ReaderAssemblies": [],
          "TextureFormats": [ { "Key": "Color", "Count": 1 } ],
          "Effects": []
        }
        """;

    [Fact]
    public void Json_ReportRoundTrips_WithCamelCaseAndStringEnums()
    {
        using var workspace = new TestWorkspace();
        ContentReadersGenerationResult result = ContentReadersGenerator.Generate(new ContentReaderGenerationOptions
        {
            ReaderStrings = [StringReaderKey, DictionaryStringString, TideReader, Texture2DReader],
            MonoGameAssemblyPath = TestWorkspace.ReferenceStubsAssemblyPath,
            OutputDirectory = workspace.PathOf("out"),
            ContentRoot = @"C:\scan\Content",
        });
        Assert.True(result.Success);

        string json = ContentReadersJson.Serialize(result.Report!);

        Assert.Contains("\"schema\": \"stardewmapi-nx.content-readers/1\"", json, StringComparison.Ordinal);
        Assert.Contains("\"readerStringsTotal\": 4", json, StringComparison.Ordinal);
        Assert.Contains("\"strategy\": \"MonoGameGenericReader\"", json, StringComparison.Ordinal);
        Assert.Contains("\"strategy\": \"MonoGamePreRegistered\"", json, StringComparison.Ordinal);
        Assert.Contains("\"strategy\": \"BakedMonoGameReader\"", json, StringComparison.Ordinal);
        Assert.Contains("\"strategy\": \"DirectReader\"", json, StringComparison.Ordinal);
        Assert.DoesNotContain("\r\n", json, StringComparison.Ordinal);

        ContentReadersReport? roundTripped = ContentReadersJson.Deserialize(json);

        Assert.NotNull(roundTripped);
        Assert.Equal(json, ContentReadersJson.Serialize(roundTripped!));
        Assert.Equal(result.Report!.ReaderStringsTotal, roundTripped!.ReaderStringsTotal);
        Assert.Equal(result.Report.ReaderTypeNamesTotal, roundTripped.ReaderTypeNamesTotal);
        Assert.Equal(result.Report.RegisteredReaderStrings, roundTripped.RegisteredReaderStrings);
        Assert.Equal(result.Report.PreRegisteredReaderStrings, roundTripped.PreRegisteredReaderStrings);
        Assert.Equal(result.Report.Mappings.Count, roundTripped.Mappings.Count);
        Assert.Equal(result.Report.KeySamples.ToArray(), roundTripped.KeySamples.ToArray());
        ContentReaderMapping dictionary = roundTripped.Mappings.Single(mapping => mapping.ReaderString == DictionaryStringString);
        Assert.Equal(ContentReaderStrategy.MonoGameGenericReader, dictionary.Strategy);
        Assert.Equal("new global::Microsoft.Xna.Framework.Content.DictionaryReader<string, string>()", dictionary.CreationExpression);
    }

    [Fact]
    public void Json_WriteFile_CreatesDirectoriesAndWritesUtf8WithoutBom()
    {
        using var workspace = new TestWorkspace();
        ContentReadersGenerationResult result = ContentReadersGenerator.Generate(new ContentReaderGenerationOptions
        {
            ReaderStrings = [StringReaderKey],
            MonoGameAssemblyPath = TestWorkspace.ReferenceStubsAssemblyPath,
            OutputDirectory = workspace.PathOf("out"),
        });
        Assert.True(result.Success);
        string path = workspace.PathOf("nested/reports/content-readers.json");

        ContentReadersJson.WriteFile(path, result.Report!);

        byte[] bytes = File.ReadAllBytes(path);
        Assert.False(bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF);
        ContentReadersReport? loaded = ContentReadersJson.Deserialize(File.ReadAllText(path));
        Assert.NotNull(loaded);
        Assert.Equal(1, loaded!.ReaderStringsTotal);
        Assert.Equal(1, loaded.PreRegisteredReaderStrings);
    }

    [Fact]
    public void ReadScanReport_DeserializesXnbScannerReport()
    {
        using var workspace = new TestWorkspace();
        string path = workspace.CreateFile("scan.json", MinimalScanReportJson);

        Result<XnbContentReport> result = ContentReadersInput.ReadScanReport(path);

        Assert.True(result.IsSuccess);
        XnbContentReport report = result.Value;
        Assert.Equal(@"C:\scan\Content", report.ContentRoot);
        Assert.Equal(2, report.TotalXnbFiles);
        Assert.Equal(["xTile.Pipeline.TideReader, xTile", StringReaderKey], report.ReaderStrings.Select(entry => entry.Key).ToArray());
        Assert.Equal([1, 3], report.ReaderStrings.Select(entry => entry.Count).ToArray());
        XnbCountEntry textureFormat = Assert.Single(report.TextureFormats);
        Assert.Equal("Color", textureFormat.Key);
        Assert.Equal(1, textureFormat.Count);
    }

    [Fact]
    public void ReadScanReport_InvalidOrMissingFile_FailsWithReason()
    {
        using var workspace = new TestWorkspace();

        Result<XnbContentReport> missing = ContentReadersInput.ReadScanReport(workspace.PathOf("missing.json"));
        Assert.True(missing.IsFailure);
        Assert.Contains("Scan report not found", missing.Error, StringComparison.Ordinal);

        string invalid = workspace.CreateFile("invalid.json", "{ not json");
        Result<XnbContentReport> bad = ContentReadersInput.ReadScanReport(invalid);
        Assert.True(bad.IsFailure);
        Assert.Contains("Failed to read scan report", bad.Error, StringComparison.Ordinal);

        Result<XnbContentReport> empty = ContentReadersInput.ReadScanReport("  ");
        Assert.True(empty.IsFailure);
    }

    [Fact]
    public void ScanContentDirectory_MissingDirectory_FailsWithReason()
    {
        using var workspace = new TestWorkspace();

        Result<XnbContentReport> result = ContentReadersInput.ScanContentDirectory(workspace.PathOf("missing-content"));

        Assert.True(result.IsFailure);
        Assert.Contains("Content root directory not found", result.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void ScanContentDirectory_EmptyDirectory_ReturnsEmptyReport()
    {
        using var workspace = new TestWorkspace();
        string content = workspace.CreateDirectory("content");

        Result<XnbContentReport> result = ContentReadersInput.ScanContentDirectory(content);

        Assert.True(result.IsSuccess);
        Assert.Equal(0, result.Value.TotalXnbFiles);
        Assert.Empty(result.Value.ReaderStrings);
    }

    [Fact]
    public void Compile_MissingProject_ReturnsFailureWithoutThrowing()
    {
        using var workspace = new TestWorkspace();

        ContentReadersCompileResult result = ContentReadersProjectBuilder.Compile(workspace.PathOf("missing/ContentReaders.csproj"), "net8.0", "ContentReaders");

        Assert.False(result.Success);
        Assert.Equal(-1, result.ExitCode);
        Assert.Contains("Project file not found", result.Output, StringComparison.Ordinal);
        Assert.Null(result.AssemblyPath);
    }

    [Fact]
    public void ProjectBuilder_ExpectedAssemblyPath_UsesConfigurationAndTargetFramework()
    {
        string project = Path.Combine(Path.GetTempPath(), "cr-tests", "ContentReaders.csproj");

        string expected = ContentReadersProjectBuilder.GetExpectedAssemblyPath(project, "net8.0", "ContentReaders", "Release");

        Assert.Equal(Path.Combine(Path.GetTempPath(), "cr-tests", "bin", "Release", "net8.0", "ContentReaders.dll"), expected);
    }
}
