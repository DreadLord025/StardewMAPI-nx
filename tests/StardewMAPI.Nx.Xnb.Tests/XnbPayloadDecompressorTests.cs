using Xunit;

namespace StardewMAPI.Nx.Xnb.Tests;

public sealed class XnbPayloadDecompressorTests
{
    [Fact]
    public void DecompressLz4_HandcraftedMatchBlock_DecodesExpectedText()
    {
        // token 0x30: 3 literals "abc"; offset 3; 4-byte match; token 0x20: 2 literals "bc".
        byte[] block = [0x30, (byte)'a', (byte)'b', (byte)'c', 0x03, 0x00, 0x20, (byte)'b', (byte)'c'];

        Result<byte[]> result = XnbPayloadDecompressor.DecompressLz4(block, 0, block.Length, decompressedSize: 9);

        Assert.True(result.IsSuccess, result.Error);
        Assert.Equal("abcabcabc", System.Text.Encoding.ASCII.GetString(result.Value));
    }

    [Fact]
    public void DecompressLz4_OverlappingMatch_CopiesRepeatedByte()
    {
        // 1 literal 'a', offset 1, match length nibble 3 (+4) = 7 => "aaaaaaaa".
        byte[] block = [0x13, (byte)'a', 0x01, 0x00];

        Result<byte[]> result = XnbPayloadDecompressor.DecompressLz4(block, 0, block.Length, decompressedSize: 8);

        Assert.True(result.IsSuccess, result.Error);
        Assert.Equal("aaaaaaaa", System.Text.Encoding.ASCII.GetString(result.Value));
    }

    [Fact]
    public void DecompressLz4_SizeMismatch_Fails()
    {
        byte[] block = SyntheticXnb.BuildLz4LiteralOnlyBlock("hello"u8.ToArray());

        Result<byte[]> result = XnbPayloadDecompressor.DecompressLz4(block, 0, block.Length, decompressedSize: 4);

        Assert.True(result.IsFailure);
    }

    [Fact]
    public void DecompressLz4_TruncatedLiteral_Fails()
    {
        byte[] block = [0x40, (byte)'a'];

        Result<byte[]> result = XnbPayloadDecompressor.DecompressLz4(block, 0, block.Length, decompressedSize: 4);

        Assert.True(result.IsFailure);
    }

    [Fact]
    public void DecompressLz4_InvalidOffset_Fails()
    {
        byte[] block = [0x10, (byte)'a', 0x05, 0x00];

        Result<byte[]> result = XnbPayloadDecompressor.DecompressLz4(block, 0, block.Length, decompressedSize: 8);

        Assert.True(result.IsFailure);
    }

    [Theory]
    [InlineData(100)]
    [InlineData(101)]
    [InlineData(0x8000)]
    [InlineData(0x8000 + 1)]
    [InlineData((0x8000 * 2) + 17)]
    public void DecompressLzx_UncompressedBlocks_RoundTripArbitraryPayload(int length)
    {
        byte[] payload = new byte[length];
        for (int i = 0; i < payload.Length; i++)
        {
            payload[i] = (byte)((i * 31) + (i >> 8));
        }

        byte[] compressed = SyntheticXnb.BuildLzxCompressedPayload(payload);
        Result<byte[]> result = XnbPayloadDecompressor.DecompressLzx(compressed, 0, compressed.Length, length);

        Assert.True(result.IsSuccess, result.Error);
        Assert.Equal(payload, result.Value);
    }

    [Fact]
    public void DecompressLzx_WrongDeclaredSize_Fails()
    {
        byte[] payload = "synthetic lzx payload"u8.ToArray();
        byte[] compressed = SyntheticXnb.BuildLzxCompressedPayload(payload);

        Result<byte[]> result = XnbPayloadDecompressor.DecompressLzx(compressed, 0, compressed.Length, payload.Length + 1);

        Assert.True(result.IsFailure);
    }

    [Fact]
    public void DecompressLzx_TruncatedStream_Fails()
    {
        byte[] payload = "synthetic lzx payload"u8.ToArray();
        byte[] compressed = SyntheticXnb.BuildLzxCompressedPayload(payload);
        byte[] truncated = compressed[..^5];

        Result<byte[]> result = XnbPayloadDecompressor.DecompressLzx(truncated, 0, truncated.Length, payload.Length);

        Assert.True(result.IsFailure);
    }
}
