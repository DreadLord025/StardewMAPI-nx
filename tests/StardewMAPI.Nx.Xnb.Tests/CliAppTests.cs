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
}
