using Xunit;

namespace StardewMAPI.Nx.Xnb.Tests;

public sealed class XnbTexture2DTests
{
    private static byte[] RgbaPixels(int width, int height)
    {
        byte[] pixels = new byte[width * height * 4];
        for (int i = 0; i < pixels.Length; i++)
        {
            pixels[i] = (byte)(i * 37 + 11);
        }

        return pixels;
    }

    private static byte[] TexturePayload(int width, int height, byte[] pixels) =>
        SyntheticXnb.BuildPayload(
            SyntheticXnb.XnaTexture2DReader,
            SyntheticXnb.TextureData(0, width, height, 1, pixels));

    [Fact]
    public void Read_UncompressedColorTexture_DecodesPixelsAndPreservesReader()
    {
        byte[] pixels = RgbaPixels(3, 2);
        byte[] xnb = SyntheticXnb.BuildUncompressedXnb(
            SyntheticXnb.XnaTexture2DReader,
            SyntheticXnb.TextureData(0, 3, 2, 1, pixels));

        Result<XnbTexture2D> result = XnbTexture2D.Read(xnb);

        Assert.True(result.IsSuccess, result.Error);
        XnbTexture2D texture = result.Value;
        Assert.Equal(3, texture.Width);
        Assert.Equal(2, texture.Height);
        Assert.Equal(0, texture.SurfaceFormatId);
        Assert.Equal(pixels, texture.Pixels);
        Assert.Equal(XnbCompression.None, texture.Header.Compression);
    }

    [Fact]
    public void Read_LzxCompressedTexture_DecodesPixels()
    {
        byte[] pixels = RgbaPixels(4, 3);
        byte[] payload = TexturePayload(4, 3, pixels);
        byte[] xnb = SyntheticXnb.BuildLzxXnb(payload);

        Result<XnbTexture2D> result = XnbTexture2D.Read(xnb);

        Assert.True(result.IsSuccess, result.Error);
        Assert.Equal(XnbCompression.Lzx, result.Value.Header.Compression);
        Assert.Equal(pixels, result.Value.Pixels);
    }

    [Fact]
    public void Read_Lz4SwitchTexture_DecodesPixels()
    {
        byte[] pixels = RgbaPixels(5, 2);
        byte[] payload = TexturePayload(5, 2, pixels);
        byte[] xnb = SyntheticXnb.BuildLz4Xnb(payload);

        Result<XnbTexture2D> result = XnbTexture2D.Read(xnb);

        Assert.True(result.IsSuccess, result.Error);
        Assert.Equal(XnbCompression.Lz4, result.Value.Header.Compression);
        Assert.Equal(pixels, result.Value.Pixels);
    }

    [Fact]
    public void WithPixels_EncodeUncompressed_RoundTripsWithWindowsHeaderAndOriginalReaderTable()
    {
        byte[] pixels = RgbaPixels(4, 4);
        byte[] payload = TexturePayload(4, 4, pixels);
        XnbTexture2D source = XnbTexture2D.Read(SyntheticXnb.BuildLzxXnb(payload)).Value;
        byte[] replaced = pixels.Reverse().ToArray();

        XnbTexture2D edited = source.WithPixels(replaced);
        byte[] encoded = edited.EncodeUncompressed();

        Assert.Equal((byte)'w', encoded[3]);
        Assert.Equal(5, encoded[4]);
        Assert.Equal(XnbFormat.FlagHiDef, encoded[5]);
        Assert.Equal((uint)encoded.Length, BitConverter.ToUInt32(encoded, 6));
        Result<XnbHeader> header = XnbHeader.Parse(encoded);
        Assert.True(header.IsSuccess, header.Error);
        Assert.Equal(XnbCompression.None, header.Value.Compression);
        Assert.Equal((uint)encoded.Length, header.Value.DeclaredSize);

        Result<XnbTexture2D> decoded = XnbTexture2D.Read(encoded);
        Assert.True(decoded.IsSuccess, decoded.Error);
        Assert.Equal(4, decoded.Value.Width);
        Assert.Equal(4, decoded.Value.Height);
        Assert.Equal(replaced, decoded.Value.Pixels);
        Assert.Equal(source.PayloadPrefix, decoded.Value.PayloadPrefix);

        Result<XnbDocument> document = XnbDocument.Read(encoded);
        Assert.True(document.IsSuccess, document.Error);
        Assert.Equal(SyntheticXnb.XnaTexture2DReader, Assert.Single(document.Value.TypeReaders).Name);
    }

    [Fact]
    public void WithPixels_WrongLength_Throws()
    {
        XnbTexture2D texture = XnbTexture2D.Read(SyntheticXnb.BuildUncompressedXnb(
            SyntheticXnb.XnaTexture2DReader,
            SyntheticXnb.TextureData(0, 2, 2, 1, RgbaPixels(2, 2)))).Value;

        Assert.Throws<ArgumentException>(() => texture.WithPixels(new byte[15]));
    }

    [Fact]
    public void EncodeUncompressed_CompressionFlags_Throws()
    {
        XnbTexture2D texture = XnbTexture2D.Read(SyntheticXnb.BuildUncompressedXnb(
            SyntheticXnb.XnaTexture2DReader,
            SyntheticXnb.TextureData(0, 1, 1, 1, RgbaPixels(1, 1)))).Value;

        Assert.Throws<ArgumentException>(() => texture.EncodeUncompressed(flags: 0x81));
    }

    [Fact]
    public void Read_NonTexturePrimaryReader_Fails()
    {
        byte[] xnb = SyntheticXnb.BuildUncompressedXnb(
            SyntheticXnb.XnaStringReader,
            SyntheticXnb.StringData("not a texture"));

        Result<XnbTexture2D> result = XnbTexture2D.Read(xnb);

        Assert.True(result.IsFailure);
        Assert.Contains("not a Texture2D", result.Error);
    }

    [Fact]
    public void Read_NonColorSurfaceFormat_Fails()
    {
        byte[] xnb = SyntheticXnb.BuildUncompressedXnb(
            SyntheticXnb.XnaTexture2DReader,
            SyntheticXnb.TextureData(6, 4, 4, 1, new byte[16]));

        Result<XnbTexture2D> result = XnbTexture2D.Read(xnb);

        Assert.True(result.IsFailure);
        Assert.Contains("surface format 6", result.Error);
    }

    [Fact]
    public void Read_MultipleMipLevels_Fails()
    {
        byte[] xnb = SyntheticXnb.BuildUncompressedXnb(
            SyntheticXnb.XnaTexture2DReader,
            SyntheticXnb.TextureData(0, 2, 2, 2, bytesPerLevel: 16));

        Result<XnbTexture2D> result = XnbTexture2D.Read(xnb);

        Assert.True(result.IsFailure);
        Assert.Contains("mip level count 2", result.Error);
    }

    [Fact]
    public void Read_DataSizeMismatch_Fails()
    {
        byte[] xnb = SyntheticXnb.BuildUncompressedXnb(
            SyntheticXnb.XnaTexture2DReader,
            SyntheticXnb.TextureData(0, 2, 2, 1, new byte[12]));

        Result<XnbTexture2D> result = XnbTexture2D.Read(xnb);

        Assert.True(result.IsFailure);
        Assert.Contains("does not match 2x2x4", result.Error);
    }

    [Fact]
    public void Read_TrailingBytesAfterPixels_Fails()
    {
        byte[] payload = TexturePayload(1, 1, RgbaPixels(1, 1));
        byte[] withTrailing = [.. payload, 0xAA];
        byte[] exact = SyntheticXnb.BuildFile((byte)'w', 5, 0x01, withTrailing);

        Result<XnbTexture2D> result = XnbTexture2D.Read(exact);

        Assert.True(result.IsFailure);
        Assert.Contains("trailing byte", result.Error);
    }

    [Fact]
    public void Read_MissingFile_Fails()
    {
        string path = Path.Combine(Path.GetTempPath(), $"missing-{Guid.NewGuid():N}.xnb");

        Result<XnbTexture2D> result = XnbTexture2D.Read(path);

        Assert.True(result.IsFailure);
        Assert.Contains("not found", result.Error);
    }
}
