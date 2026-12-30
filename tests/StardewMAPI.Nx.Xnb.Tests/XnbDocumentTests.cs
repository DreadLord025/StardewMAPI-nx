using Xunit;

namespace StardewMAPI.Nx.Xnb.Tests;

public sealed class XnbDocumentTests
{
    [Fact]
    public void Read_UncompressedTextureXnb_ParsesReaderTableAndTextureInfo()
    {
        byte[] xnb = SyntheticXnb.BuildUncompressedXnb(
            SyntheticXnb.XnaTexture2DReader,
            SyntheticXnb.TextureData(surfaceFormat: 6, width: 64, height: 32, levelCount: 2));

        Result<XnbDocument> result = XnbDocument.Read(xnb);

        Assert.True(result.IsSuccess, result.Error);
        XnbDocument document = result.Value;
        Assert.Equal(XnbCompression.None, document.Header.Compression);
        XnbTypeReaderInfo reader = Assert.Single(document.TypeReaders);
        Assert.Equal(SyntheticXnb.XnaTexture2DReader, reader.Name);
        Assert.Equal("Microsoft.Xna.Framework.Content.Texture2DReader", reader.TypeName);
        Assert.Equal("Microsoft.Xna.Framework.Graphics, Version=4.0.0.0, Culture=neutral, PublicKeyToken=842cf8be1de50553", reader.AssemblyQualification);
        Assert.Equal(0, reader.Version);
        Assert.Equal(0, document.SharedResourceCount);
        Assert.Equal(1, document.PrimaryReaderIndex);
        Assert.Equal("Microsoft.Xna.Framework.Content.Texture2DReader", document.PrimaryReaderTypeName);
        XnbTextureInfo texture = Assert.IsType<XnbTextureInfo>(document.Texture);
        Assert.Equal(6, texture.SurfaceFormatId);
        Assert.Equal("Dxt5", texture.SurfaceFormatName);
        Assert.Equal(64, texture.Width);
        Assert.Equal(32, texture.Height);
        Assert.Equal(2, texture.LevelCount);
        Assert.Null(document.Effect);
    }

    [Fact]
    public void Read_UncompressedEffectXnb_ParsesMgfxHeader()
    {
        byte[] xnb = SyntheticXnb.BuildUncompressedXnb(
            SyntheticXnb.MonoGame3861EffectReader,
            SyntheticXnb.EffectData(mgfxVersion: 11, profileId: 80, effectKey: 0x12345678));

        Result<XnbDocument> result = XnbDocument.Read(xnb);

        Assert.True(result.IsSuccess, result.Error);
        MgfxHeader effect = Assert.IsType<MgfxHeader>(result.Value.Effect);
        Assert.True(effect.HasSignature);
        Assert.Equal("MGFX", effect.Signature);
        Assert.Equal(11, effect.Version);
        Assert.Equal(80, effect.ProfileId);
        Assert.Equal("Vulkan", effect.ProfileName);
        Assert.Equal(0x12345678, effect.EffectKey);
        Assert.Equal(10, effect.DataSize);
        Assert.True(effect.IsVulkanProfile);
        Assert.True(effect.IsVersionAcceptedByMonoGame3861);
        Assert.True(effect.IsLoadableByDesktopVk3861);
    }

    [Fact]
    public void Read_LegacyMonoGame380EffectXnb_IsNotLoadableByDesktopVk()
    {
        // Mirrors Stardew Valley 1.6.15's Effects/ShadowRemoveMG3.8.0.xnb: MGFX v9, OpenGL profile.
        byte[] xnb = SyntheticXnb.BuildUncompressedXnb(
            SyntheticXnb.MonoGame380EffectReader,
            SyntheticXnb.EffectData(mgfxVersion: 9, profileId: 0, effectKey: unchecked((int)0xDB2B1159)),
            platform: (byte)'d',
            flags: 0x00);

        Result<XnbDocument> result = XnbDocument.Read(xnb);

        Assert.True(result.IsSuccess, result.Error);
        MgfxHeader effect = Assert.IsType<MgfxHeader>(result.Value.Effect);
        Assert.True(effect.HasSignature);
        Assert.Equal(9, effect.Version);
        Assert.Equal(0, effect.ProfileId);
        Assert.Equal("OpenGL", effect.ProfileName);
        Assert.False(effect.IsVulkanProfile);
        Assert.False(effect.IsVersionAcceptedByMonoGame3861);
        Assert.False(effect.IsLoadableByDesktopVk3861);
    }

    [Fact]
    public void Read_VulkanProfileWithLegacyVersion_IsNotLoadableByDesktopVk()
    {
        byte[] xnb = SyntheticXnb.BuildUncompressedXnb(
            SyntheticXnb.MonoGame3861EffectReader,
            SyntheticXnb.EffectData(mgfxVersion: 9, profileId: 80, effectKey: 1));

        MgfxHeader effect = Assert.IsType<MgfxHeader>(XnbDocument.Read(xnb).Value.Effect);

        Assert.True(effect.IsVulkanProfile);
        Assert.False(effect.IsVersionAcceptedByMonoGame3861);
        Assert.False(effect.IsLoadableByDesktopVk3861);
    }

    [Fact]
    public void Read_EffectPayloadWithoutMgfxSignature_ReportsInvalidSignature()
    {
        byte[] xnb = SyntheticXnb.BuildUncompressedXnb(
            SyntheticXnb.XnaEffectReader,
            SyntheticXnb.EffectDataWithRawBytes([0x3F, 0x0B, 0x3F, 0x3F, 0x10, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00]));

        MgfxHeader effect = Assert.IsType<MgfxHeader>(XnbDocument.Read(xnb).Value.Effect);

        Assert.False(effect.HasSignature);
        Assert.False(effect.IsLoadableByDesktopVk3861);
        Assert.Equal(12, effect.DataSize);
    }

    [Fact]
    public void Read_SpriteFontLikeXnb_ParsesMultipleReadersAndSharedResourceCount()
    {
        byte[] xnb = SyntheticXnb.BuildUncompressedXnb(
            SyntheticXnb.XnaSpriteFontReader,
            [0x00],
            additionalReaders: [SyntheticXnb.XnaTexture2DReader],
            sharedResources: 1);

        Result<XnbDocument> result = XnbDocument.Read(xnb);

        Assert.True(result.IsSuccess, result.Error);
        XnbDocument document = result.Value;
        Assert.Equal(2, document.TypeReaders.Count);
        Assert.Equal("Microsoft.Xna.Framework.Content.SpriteFontReader", document.PrimaryReaderTypeName);
        Assert.Equal("Microsoft.Xna.Framework.Content.Texture2DReader", document.TypeReaders[1].TypeName);
        Assert.Equal(1, document.SharedResourceCount);
        Assert.Null(document.Texture);
    }

    [Fact]
    public void Read_LzxCompressedTextureXnb_DecompressesSingleChunk()
    {
        byte[] payload = SyntheticXnb.BuildPayload(
            SyntheticXnb.XnaTexture2DReader,
            SyntheticXnb.TextureData(surfaceFormat: 0, width: 8, height: 8, levelCount: 1, bytesPerLevel: 256));
        byte[] xnb = SyntheticXnb.BuildLzxXnb(payload);

        Result<XnbDocument> result = XnbDocument.Read(xnb);

        Assert.True(result.IsSuccess, result.Error);
        Assert.Equal(XnbCompression.Lzx, result.Value.Header.Compression);
        Assert.Equal(payload.Length, (int)result.Value.Header.DecompressedSize);
        XnbTextureInfo texture = Assert.IsType<XnbTextureInfo>(result.Value.Texture);
        Assert.Equal("Color", texture.SurfaceFormatName);
        Assert.Equal(8, texture.Width);
        Assert.Equal(8, texture.Height);
    }

    [Fact]
    public void Read_LzxCompressedLargePayload_DecompressesMultipleChunks()
    {
        // More than two 32 KiB LZX frames, with an odd total payload length to exercise padding.
        byte[] payload = SyntheticXnb.BuildPayload(
            SyntheticXnb.XnaStringReader,
            SyntheticXnb.StringData(new string('A', 70_001)));
        byte[] xnb = SyntheticXnb.BuildLzxXnb(payload);

        Result<XnbDocument> result = XnbDocument.Read(xnb);

        Assert.True(result.IsSuccess, result.Error);
        Assert.Equal("Microsoft.Xna.Framework.Content.StringReader", result.Value.PrimaryReaderTypeName);
        Assert.Equal(payload.Length, (int)result.Value.Header.DecompressedSize);
    }

    [Fact]
    public void Read_Lz4CompressedTextureXnb_DecompressesLiteralOnlyBlock()
    {
        byte[] payload = SyntheticXnb.BuildPayload(
            SyntheticXnb.XnaTexture2DReader,
            SyntheticXnb.TextureData(surfaceFormat: 0, width: 4, height: 4, levelCount: 1, bytesPerLevel: 64));
        byte[] xnb = SyntheticXnb.BuildLz4Xnb(payload);

        Result<XnbDocument> result = XnbDocument.Read(xnb);

        Assert.True(result.IsSuccess, result.Error);
        Assert.Equal(XnbCompression.Lz4, result.Value.Header.Compression);
        XnbTextureInfo texture = Assert.IsType<XnbTextureInfo>(result.Value.Texture);
        Assert.Equal(4, texture.Width);
        Assert.Equal(4, texture.Height);
    }

    [Fact]
    public void Read_UnsupportedCompressionFlags_Fails()
    {
        byte[] bytes = new byte[14];
        bytes[0] = (byte)'X';
        bytes[1] = (byte)'N';
        bytes[2] = (byte)'B';
        bytes[3] = (byte)'w';
        bytes[4] = 5;
        bytes[5] = 0xC1;
        bytes[6] = 14;

        Result<XnbDocument> result = XnbDocument.Read(bytes);

        Assert.True(result.IsFailure);
        Assert.Contains("Unsupported XNB compression", result.Error!, StringComparison.Ordinal);
    }

    [Fact]
    public void Read_DeclaredSizeLargerThanFile_Fails()
    {
        byte[] xnb = SyntheticXnb.BuildUncompressedXnb(SyntheticXnb.XnaStringReader, SyntheticXnb.StringData("hello"));
        byte[] truncated = xnb[..^3];

        Result<XnbDocument> result = XnbDocument.Read(truncated);

        Assert.True(result.IsFailure);
        Assert.Contains("exceeds the file length", result.Error!, StringComparison.Ordinal);
    }

    [Fact]
    public void Read_LzxDeclaredSizeSmallerThanChunks_FailsWithoutThrowing()
    {
        byte[] payload = new byte[0x8000 * 2];
        new Random(11).NextBytes(payload);
        byte[] xnb = SyntheticXnb.BuildLzxXnb(payload);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(xnb.AsSpan(10, 4), 128);

        Exception? exception = Record.Exception(() => _ = XnbDocument.Read(xnb));
        Result<XnbDocument> result = XnbDocument.Read(xnb);

        Assert.Null(exception);
        Assert.True(result.IsFailure);
        Assert.Contains("declared decompressed size", result.Error!, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Read_CorruptedLzxBlockSize_Fails()
    {
        byte[] payload = SyntheticXnb.BuildPayload(
            SyntheticXnb.XnaTexture2DReader,
            SyntheticXnb.TextureData(0, 8, 8, 1));
        byte[] xnb = SyntheticXnb.BuildLzxXnb(payload);
        // Corrupt the big-endian compressed block size right after the 14-byte header.
        xnb[14] = 0xFF;
        xnb[15] = 0xFF;

        Result<XnbDocument> result = XnbDocument.Read(xnb);

        Assert.True(result.IsFailure);
    }

    [Fact]
    public void Read_TruncatedTexturePayload_Fails()
    {
        byte[] xnb = SyntheticXnb.BuildUncompressedXnb(SyntheticXnb.XnaTexture2DReader, [0x01, 0x02, 0x03]);

        Result<XnbDocument> result = XnbDocument.Read(xnb);

        Assert.True(result.IsFailure);
        Assert.Contains("Texture2D", result.Error!, StringComparison.Ordinal);
    }

    [Fact]
    public void Read_TruncatedReaderTable_Fails()
    {
        byte[] xnb = SyntheticXnb.BuildUncompressedXnb(SyntheticXnb.XnaStringReader, SyntheticXnb.StringData("hello"));
        byte[] truncated = xnb[..(10 + 3)];
        // Keep the declared size consistent with the truncation so payload parsing is reached.
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(truncated.AsSpan(6, 4), (uint)truncated.Length);

        Result<XnbDocument> result = XnbDocument.Read(truncated);

        Assert.True(result.IsFailure);
        Assert.Contains("type-reader", result.Error!, StringComparison.Ordinal);
    }

    [Fact]
    public void Read_NotXnb_Fails()
    {
        Result<XnbDocument> result = XnbDocument.Read([0x01, 0x02, 0x03]);
        Assert.True(result.IsFailure);
        Assert.Contains("XNB", result.Error!, StringComparison.Ordinal);
    }

    [Fact]
    public void Read_FileOnDisk_Parses()
    {
        using var temp = new TempDirectory();
        byte[] xnb = SyntheticXnb.BuildUncompressedXnb(
            SyntheticXnb.XnaTexture2DReader,
            SyntheticXnb.TextureData(0, 16, 16, 1));
        string path = temp.WriteBytes("LooseSprites/Test.xnb", xnb);

        Result<XnbDocument> result = XnbDocument.Read(path);

        Assert.True(result.IsSuccess, result.Error);
        Assert.Equal(16, result.Value.Texture!.Width);
    }

    [Fact]
    public void Read_MissingFile_Fails()
    {
        Result<XnbDocument> result = XnbDocument.Read(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".xnb"));
        Assert.True(result.IsFailure);
        Assert.Contains("not found", result.Error!, StringComparison.OrdinalIgnoreCase);
    }
}
