using Xunit;

namespace StardewMAPI.Nx.Xnb.Tests;

public sealed class XnbContentScannerTests
{
    private static XnbCountEntry Find(IReadOnlyList<XnbCountEntry> entries, string key)
        => Assert.Single(entries, entry => entry.Key == key);

    [Fact]
    public void Scan_SyntheticContentTree_BuildsInventory()
    {
        using var temp = new TempDirectory();
        temp.WriteBytes(
            "Animals/Chicken.xnb",
            SyntheticXnb.BuildUncompressedXnb(SyntheticXnb.XnaTexture2DReader, SyntheticXnb.TextureData(0, 8, 8, 1)));
        temp.WriteBytes(
            "LooseSprites/Cursors.xnb",
            SyntheticXnb.BuildLzxXnb(SyntheticXnb.BuildPayload(
                SyntheticXnb.XnaTexture2DReader,
                SyntheticXnb.TextureData(0, 64, 64, 1, 32))));
        temp.WriteBytes(
            "Data/Objects.xnb",
            SyntheticXnb.BuildUncompressedXnb(
                SyntheticXnb.XnaListOfStringReader,
                SyntheticXnb.StringData("value")));
        temp.WriteBytes(
            "Effects/ShadowRemoveMG3.8.0.xnb",
            SyntheticXnb.BuildUncompressedXnb(
                SyntheticXnb.MonoGame380EffectReader,
                SyntheticXnb.EffectData(9, 0, unchecked((int)0xDB2B1159)),
                platform: (byte)'d',
                flags: 0x00));
        temp.WriteBytes(
            "Effects/ShadowRemove.vk.xnb",
            SyntheticXnb.BuildUncompressedXnb(
                SyntheticXnb.MonoGame3861EffectReader,
                SyntheticXnb.EffectData(11, 80, 0x0BADF00D)));
        temp.WriteBytes(
            "Fonts/Chinese.xnb",
            SyntheticXnb.BuildUncompressedXnb("BmFont.XmlSourceReader, BmFont, Version=2012.1.7.0, Culture=neutral, PublicKeyToken=null", [0x01]));
        temp.WriteBytes("Broken/NotAnXnb.xnb", "this is not an xnb"u8.ToArray());
        temp.WriteBytes("notes.txt", "ignored"u8.ToArray());

        Result<XnbContentReport> result = XnbContentScanner.Scan(temp.Root);

        Assert.True(result.IsSuccess, result.Error);
        XnbContentReport report = result.Value;
        Assert.Equal(7, report.TotalXnbFiles);
        Assert.Equal(6, report.ParsedFiles);
        XnbScanFailure failure = Assert.Single(report.Failures);
        Assert.Equal("Broken/NotAnXnb.xnb", failure.Path);
        Assert.Contains("XNB", failure.Error, StringComparison.Ordinal);

        Assert.Equal(5, Find(report.Platforms, "w (Windows (XNA / DirectX))").Count);
        Assert.Equal(1, Find(report.Platforms, "d (DesktopGL)").Count);
        Assert.Equal(4, Find(report.Flags, "0x01 (HiDef)").Count);
        Assert.Equal(1, Find(report.Flags, "0x81 (HiDef, LZX)").Count);
        Assert.Equal(1, Find(report.Flags, "0x00 (none)").Count);
        Assert.Equal(6, Find(report.Versions, "v5").Count);

        Assert.Equal(2, Find(report.PrimaryReaderTypeNames, "Microsoft.Xna.Framework.Content.Texture2DReader").Count);
        Assert.Equal(1, Find(report.PrimaryReaderTypeNames, "Microsoft.Xna.Framework.Content.ListReader`1[[System.String, mscorlib, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089]]").Count);
        Assert.Equal(1, Find(report.PrimaryReaderTypeNames, "BmFont.XmlSourceReader").Count);
        Assert.Equal(2, Find(report.PrimaryReaderTypeNames, "Microsoft.Xna.Framework.Content.EffectReader").Count);
        Assert.Equal(2, Find(report.ReaderTypeNames, "Microsoft.Xna.Framework.Content.Texture2DReader").Count);

        Assert.Equal(1, Find(report.ReaderAssemblies, "(none)").Count);
        Assert.Equal(1, Find(report.ReaderAssemblies, "MonoGame.Framework, Version=3.8.0.1641, Culture=neutral, PublicKeyToken=null").Count);
        Assert.Equal(1, Find(report.ReaderAssemblies, "MonoGame.Framework, Version=3.8.3.1, Culture=neutral, PublicKeyToken=null").Count);
        Assert.Equal(1, Find(report.ReaderAssemblies, "BmFont, Version=2012.1.7.0, Culture=neutral, PublicKeyToken=null").Count);
        Assert.Equal(2, Find(report.ReaderAssemblies, "Microsoft.Xna.Framework.Graphics, Version=4.0.0.0, Culture=neutral, PublicKeyToken=842cf8be1de50553").Count);

        Assert.Equal(2, Find(report.TextureFormats, "Color").Count);

        Assert.Equal(2, report.Effects.Count);
        XnbEffectReport legacy = Assert.Single(report.Effects, effect => effect.Path == "Effects/ShadowRemoveMG3.8.0.xnb");
        Assert.Equal("d (DesktopGL)", legacy.Platform);
        Assert.Equal("0x00 (none)", legacy.Flags);
        Assert.Equal("MGFX", legacy.MgfxSignature);
        Assert.Equal(9, legacy.MgfxVersion);
        Assert.Equal(0, legacy.MgfxProfileId);
        Assert.Equal("OpenGL", legacy.MgfxProfileName);
        Assert.False(legacy.LoadableByDesktopVk3861);
        XnbEffectReport rebuilt = Assert.Single(report.Effects, effect => effect.Path == "Effects/ShadowRemove.vk.xnb");
        Assert.Equal(11, rebuilt.MgfxVersion);
        Assert.Equal(80, rebuilt.MgfxProfileId);
        Assert.Equal("Vulkan", rebuilt.MgfxProfileName);
        Assert.True(rebuilt.LoadableByDesktopVk3861);
        Assert.Equal(SyntheticXnb.MonoGame3861EffectReader, Assert.Single(rebuilt.ReaderStrings));

        Assert.True(report.TotalXnbBytes > 0);
        Assert.True(report.TotalDecompressedPayloadBytes > 0);
    }

    [Fact]
    public void Scan_MissingDirectory_Fails()
    {
        string missing = Path.Combine(Path.GetTempPath(), "stardewmapi-missing-" + Guid.NewGuid().ToString("N"));
        Result<XnbContentReport> result = XnbContentScanner.Scan(missing);
        Assert.True(result.IsFailure);
        Assert.Contains("not found", result.Error!, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Scan_BlankRoot_Fails()
    {
        Result<XnbContentReport> result = XnbContentScanner.Scan(" ");
        Assert.True(result.IsFailure);
    }

    [Fact]
    public void Scan_EmptyDirectory_ReturnsZeroCounts()
    {
        using var temp = new TempDirectory();

        Result<XnbContentReport> result = XnbContentScanner.Scan(temp.Root);

        Assert.True(result.IsSuccess, result.Error);
        XnbContentReport report = result.Value;
        Assert.Equal(0, report.TotalXnbFiles);
        Assert.Equal(0, report.ParsedFiles);
        Assert.Empty(report.Failures);
        Assert.Empty(report.Effects);
        Assert.Empty(report.PrimaryReaderTypeNames);
    }

    [Fact]
    public void Scan_Report_SerializesWithSourceGeneratedJson()
    {
        using var temp = new TempDirectory();
        temp.WriteBytes(
            "Texture.xnb",
            SyntheticXnb.BuildUncompressedXnb(SyntheticXnb.XnaTexture2DReader, SyntheticXnb.TextureData(0, 4, 4, 1)));
        XnbContentReport report = XnbContentScanner.Scan(temp.Root).Value;

        string json = System.Text.Json.JsonSerializer.Serialize(report, XnbJsonContext.Default.XnbContentReport);

        Assert.Contains("\"TotalXnbFiles\": 1", json, StringComparison.Ordinal);
        Assert.Contains("\"Key\": \"Color\"", json, StringComparison.Ordinal);
        Assert.Contains("\"TextureFormats\"", json, StringComparison.Ordinal);
    }
}
