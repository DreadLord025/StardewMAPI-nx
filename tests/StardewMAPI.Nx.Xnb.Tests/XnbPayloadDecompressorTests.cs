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

    [Fact]
    public void DecompressLzx_DeclaredSizeSmallerThanChunk_FailsBeforeWritingChunk()
    {
        byte[] payload = new byte[0x8000 * 2];
        new Random(77).NextBytes(payload);
        byte[] compressed = SyntheticXnb.BuildLzxCompressedPayload(payload);

        Result<byte[]> result = XnbPayloadDecompressor.DecompressLzx(compressed, 0, compressed.Length, decompressedSize: 1);

        Assert.True(result.IsFailure);
        Assert.Contains("declared decompressed size", result.Error!, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void DecompressLzx_IntelE8FlaggedStream_DecodesLikeRuntime()
    {
        byte[] payload = "intel e8 flagged lzx payload"u8.ToArray();
        byte[] compressed = SyntheticXnb.BuildLzxCompressedPayload(payload, intelFilesize: 0x1234);

        Result<byte[]> result = XnbPayloadDecompressor.DecompressLzx(compressed, 0, compressed.Length, payload.Length);

        Assert.True(result.IsSuccess, result.Error);
        Assert.Equal(payload, result.Value);
    }

    [Fact]
    public void DecompressLzx_OverSubscribedPreTreeTable_FailsWithoutThrowing()
    {
        // Hand-crafted LZX verbatim block whose 20 pre-tree code lengths are all 12 bits. That over-subscribes
        // the pre-tree and used to index past the decode table inside MakeDecodeTable.
        var bits = new List<int>();
        void WriteBits(uint value, int count)
        {
            for (int i = count - 1; i >= 0; i--)
            {
                bits.Add((int)((value >> i) & 1));
            }
        }

        WriteBits(0, 1); // intel flag
        WriteBits(1, 3); // verbatim block type
        WriteBits(0x100, 24); // block length
        for (int i = 0; i < 20; i++)
        {
            WriteBits(12, 4); // 20 pre-tree lengths, each 12 bits
        }

        while (bits.Count % 16 != 0)
        {
            bits.Add(0);
        }

        byte[] block = new byte[bits.Count / 8];
        for (int i = 0; i < bits.Count; i++)
        {
            if (bits[i] != 0)
            {
                block[i / 8] |= (byte)(1 << (7 - (i % 8)));
            }
        }

        const int frameSize = 64;
        byte[] chunk = new byte[5 + block.Length];
        chunk[0] = 0xFF;
        chunk[1] = (byte)(frameSize >> 8);
        chunk[2] = (byte)(frameSize & 0xFF);
        chunk[3] = (byte)(block.Length >> 8);
        chunk[4] = (byte)(block.Length & 0xFF);
        block.CopyTo(chunk, 5);

        Exception? exception = Record.Exception(() => _ = XnbPayloadDecompressor.DecompressLzx(chunk, 0, chunk.Length, frameSize));
        Assert.Null(exception);
        Result<byte[]> result = XnbPayloadDecompressor.DecompressLzx(chunk, 0, chunk.Length, frameSize);
        Assert.True(result.IsFailure);
    }

    [Fact]
    public void DecompressLz4_LiteralLengthOverflow_FailsInsteadOfThrowing()
    {
        byte[] block = new byte[3 + 8_500_000];
        block[0] = 0xF0;
        Array.Fill(block, (byte)0xFF, 1, 8_500_000);
        block[^1] = 0x00;
        block[^2] = 0x00;

        Result<byte[]> result = XnbPayloadDecompressor.DecompressLz4(block, 0, block.Length, decompressedSize: 64);

        Assert.True(result.IsFailure);
        Assert.Contains("declared decompressed size", result.Error!, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void DecompressLz4_MatchLengthOverflow_FailsInsteadOfThrowing()
    {
        byte[] block = new byte[4 + 8_500_000];
        block[0] = 0x1F; // 1 literal + match length nibble 15
        block[1] = (byte)'a';
        block[2] = 0x01;
        block[3] = 0x00;
        Array.Fill(block, (byte)0xFF, 4, 8_500_000);

        Result<byte[]> result = XnbPayloadDecompressor.DecompressLz4(block, 0, block.Length, decompressedSize: 64);

        Assert.True(result.IsFailure);
        Assert.Contains("declared decompressed size", result.Error!, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void DecompressLz4_ImplausibleDeclaredSize_FailsWithoutLargeAllocation()
    {
        byte[] block = [0xF0, 0x41, 0x00, 0x00];

        Result<byte[]> result = XnbPayloadDecompressor.DecompressLz4(block, 0, block.Length, decompressedSize: 500 * 1024 * 1024);

        Assert.True(result.IsFailure);
        Assert.Contains("cannot be produced", result.Error!, StringComparison.OrdinalIgnoreCase);
    }
}
