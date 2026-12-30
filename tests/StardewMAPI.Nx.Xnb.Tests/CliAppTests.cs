using System.Text.Json;
using StardewMAPI.Nx.Xnb.Cli;
using Xunit;

namespace StardewMAPI.Nx.Xnb.Tests;

public sealed class CliAppTests
{
    private static (int ExitCode, string StdOut, string StdErr) Run(params string[] args)
    {
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        int exitCode = CliApp.Run(args, stdout, stderr);
        return (exitCode, stdout.ToString(), stderr.ToString());
    }

    [Fact]
    public void Run_NoArguments_ReturnsUsageError()
    {
        (int exitCode, string stdout, string stderr) = Run();

        Assert.Equal(2, exitCode);
        Assert.Empty(stdout);
        Assert.Contains("Usage:", stderr, StringComparison.Ordinal);
    }

    [Fact]
    public void Run_Help_ReturnsZero()
    {
        (int exitCode, string stdout, string stderr) = Run("--help");

        Assert.Equal(0, exitCode);
        Assert.Contains("scan", stdout, StringComparison.Ordinal);
        Assert.Contains("inspect", stdout, StringComparison.Ordinal);
        Assert.Empty(stderr);
    }

    [Fact]
    public void Run_UnknownCommand_ReturnsUsageError()
    {
        (int exitCode, _, string stderr) = Run("frobnicate");

        Assert.Equal(2, exitCode);
        Assert.Contains("Unknown command", stderr, StringComparison.Ordinal);
    }

    [Fact]
    public void Run_Inspect_EffectFile_PrintsEffectDetails()
    {
        using var temp = new TempDirectory();
        string path = temp.WriteBytes(
            "ShadowRemoveMG3.8.0.xnb",
            SyntheticXnb.BuildUncompressedXnb(
                SyntheticXnb.MonoGame380EffectReader,
                SyntheticXnb.EffectData(9, 0, unchecked((int)0xDB2B1159)),
                platform: (byte)'d',
                flags: 0x00));

        (int exitCode, string stdout, string stderr) = Run("inspect", path);

        Assert.Equal(0, exitCode);
        Assert.Empty(stderr);
        Assert.Contains("Microsoft.Xna.Framework.Content.EffectReader", stdout, StringComparison.Ordinal);
        Assert.Contains("MGFX version=9 profile=0 (OpenGL)", stdout, StringComparison.Ordinal);
        Assert.Contains("loadableByDesktopVk3861=False", stdout, StringComparison.Ordinal);
    }

    [Fact]
    public void Run_Inspect_Json_EmitsDocumentJson()
    {
        using var temp = new TempDirectory();
        string path = temp.WriteBytes(
            "Texture.xnb",
            SyntheticXnb.BuildUncompressedXnb(SyntheticXnb.XnaTexture2DReader, SyntheticXnb.TextureData(0, 32, 16, 1)));

        (int exitCode, string stdout, _) = Run("inspect", path, "--json");

        Assert.Equal(0, exitCode);
        using JsonDocument document = JsonDocument.Parse(stdout);
        Assert.Equal("Texture2DReader", document.RootElement.GetProperty("TypeReaders")[0].GetProperty("Name").GetString()!.Split(',')[0].Split('.')[^1]);
        Assert.Equal(32, document.RootElement.GetProperty("Texture").GetProperty("Width").GetInt32());
    }

    [Fact]
    public void Run_Inspect_MissingFile_Returns1()
    {
        (int exitCode, _, string stderr) = Run("inspect", Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".xnb"));

        Assert.Equal(1, exitCode);
        Assert.Contains("error:", stderr, StringComparison.Ordinal);
    }

    [Fact]
    public void Run_Scan_WritesJsonReportAndReturnsZero()
    {
        using var temp = new TempDirectory();
        temp.WriteBytes(
            "Content/Texture.xnb",
            SyntheticXnb.BuildUncompressedXnb(SyntheticXnb.XnaTexture2DReader, SyntheticXnb.TextureData(0, 8, 8, 1)));
        string jsonPath = Path.Combine(temp.Root, "out", "report.json");

        (int exitCode, string stdout, string stderr) = Run("scan", Path.Combine(temp.Root, "Content"), "--json", jsonPath);

        Assert.Equal(0, exitCode);
        Assert.Empty(stderr);
        Assert.Contains("Scanned 1 XNB files", stdout, StringComparison.Ordinal);
        Assert.True(File.Exists(jsonPath));
        using JsonDocument document = JsonDocument.Parse(File.ReadAllText(jsonPath));
        Assert.Equal(1, document.RootElement.GetProperty("TotalXnbFiles").GetInt32());
        Assert.Equal("Color", document.RootElement.GetProperty("TextureFormats")[0].GetProperty("Key").GetString());
    }

    [Fact]
    public void Run_Scan_WithMalformedFile_Returns3AndStillWritesReport()
    {
        using var temp = new TempDirectory();
        temp.WriteBytes("Content/Broken.xnb", "garbage"u8.ToArray());
        string jsonPath = Path.Combine(temp.Root, "report.json");

        (int exitCode, string stdout, _) = Run("scan", Path.Combine(temp.Root, "Content"), "--json", jsonPath);

        Assert.Equal(3, exitCode);
        Assert.Contains("1 failed", stdout, StringComparison.Ordinal);
        Assert.True(File.Exists(jsonPath));
    }

    [Fact]
    public void Run_Scan_MissingDirectory_Returns1()
    {
        (int exitCode, _, string stderr) = Run("scan", Path.Combine(Path.GetTempPath(), "stardewmapi-missing-" + Guid.NewGuid().ToString("N")));

        Assert.Equal(1, exitCode);
        Assert.Contains("error:", stderr, StringComparison.Ordinal);
    }

    [Fact]
    public void Run_Scan_MissingRoot_ReturnsUsageError()
    {
        (int exitCode, _, string stderr) = Run("scan");

        Assert.Equal(2, exitCode);
        Assert.Contains("Missing required argument", stderr, StringComparison.Ordinal);
    }

    [Fact]
    public void Run_Scan_InvalidJsonPath_Returns1WithoutThrowing()
    {
        using var temp = new TempDirectory();
        temp.WriteBytes(
            "Content/Texture.xnb",
            SyntheticXnb.BuildUncompressedXnb(SyntheticXnb.XnaTexture2DReader, SyntheticXnb.TextureData(0, 8, 8, 1)));

        (int exitCode, _, string stderr) = Run("scan", Path.Combine(temp.Root, "Content"), "--json", "bad\0report.json");

        Assert.Equal(1, exitCode);
        Assert.Contains("error:", stderr, StringComparison.Ordinal);
    }

    [Fact]
    public void Run_Lz4_MalformedDeclaredSize_ReportsFailureAndContinues()
    {
        using var temp = new TempDirectory();
        byte[] bad = new byte[20];
        bad[0] = (byte)'X';
        bad[1] = (byte)'N';
        bad[2] = (byte)'B';
        bad[3] = (byte)'w';
        bad[4] = 5;
        bad[5] = XnbFormat.FlagLz4;
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(bad.AsSpan(6, 4), (uint)bad.Length);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(bad.AsSpan(10, 4), int.MaxValue);
        string badPath = temp.WriteBytes("Content/Bad.xnb", bad);

        byte[] payload = SyntheticXnb.BuildPayload(
            SyntheticXnb.XnaStringReader,
            SyntheticXnb.StringData("hello hello hello hello hello hello hello hello"));
        string goodPath = temp.WriteBytes("Content/Maps/Good.xnb", SyntheticXnb.BuildLzxXnb(payload));

        (int exitCode, _, string stderr) = Run("lz4", Path.Combine(temp.Root, "Content"), "--apply");

        Assert.Equal(3, exitCode);
        Assert.Contains("Bad.xnb", stderr, StringComparison.Ordinal);
        Assert.Equal(0x40, File.ReadAllBytes(badPath)[5]);
        Assert.Equal(0x41, File.ReadAllBytes(goodPath)[5]);
    }

    [Fact]
    public void Run_Lz4_DryRunThenApply_TranscodesOnlySelectedCategories()
    {
        using var temp = new TempDirectory();
        byte[] payload = SyntheticXnb.BuildPayload(
            SyntheticXnb.XnaStringReader,
            SyntheticXnb.StringData("hello hello hello hello hello hello hello hello"));
        string mapPath = temp.WriteBytes("Content/Maps/Farm.xnb", SyntheticXnb.BuildLzxXnb(payload));
        string dataPath = temp.WriteBytes("Content/Data/Objects.xnb", SyntheticXnb.BuildLzxXnb(payload));
        byte[] dataOriginal = File.ReadAllBytes(dataPath);

        (int dryCode, string dryOut, string dryErr) = Run("lz4", Path.Combine(temp.Root, "Content"), "--categories", "Maps");
        Assert.Equal(0, dryCode);
        Assert.Empty(dryErr);
        Assert.Contains("XNB->LZ4 dry run: 1 of 1 compressed XNB files rewritten", dryOut, StringComparison.Ordinal);
        Assert.Equal(0x81, File.ReadAllBytes(mapPath)[5]); // dry run leaves the file untouched

        (int applyCode, string applyOut, string applyErr) = Run("lz4", Path.Combine(temp.Root, "Content"), "--apply", "--categories", "Maps");
        Assert.Equal(0, applyCode);
        Assert.Empty(applyErr);
        Assert.Contains("XNB->LZ4 applied: 1 of 1 compressed XNB files rewritten", applyOut, StringComparison.Ordinal);

        byte[] transcoded = File.ReadAllBytes(mapPath);
        Assert.Equal(0x41, transcoded[5]); // HiDef + LZ4
        Result<byte[]> decoded = XnbPayloadDecompressor.DecompressLz4(transcoded, 14, transcoded.Length - 14, payload.Length);
        Assert.True(decoded.IsSuccess, decoded.Error);
        Assert.Equal(payload, decoded.Value);
        Assert.Equal(dataOriginal, File.ReadAllBytes(dataPath)); // category not selected -> untouched
    }
}
