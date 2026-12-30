using System.Text;
using Xunit;

namespace StardewMAPI.Nx.Xnb.Tests;

public sealed class XnbLz4TranscoderTests
{
    private static byte[] BuildStringPayload(string text)
        => SyntheticXnb.BuildPayload(SyntheticXnb.XnaStringReader, SyntheticXnb.StringData(text));

    [Fact]
    public void ToLz4_LzxStringXnb_RoundTripsThroughLz4HeaderAndDecompressor()
    {
        var text = new StringBuilder();
        for (int i = 0; i < 2000; i++)
        {
            text.Append("spring 27 year 1: the quick brown fox jumps over the lazy dog. ");
        }

        byte[] payload = BuildStringPayload(text.ToString());
        byte[] input = SyntheticXnb.BuildLzxXnb(payload);

        Result<XnbTranscodeResult> result = XnbLz4Transcoder.ToLz4(input);

        Assert.True(result.IsSuccess, result.Error);
        XnbTranscodeResult transcoded = result.Value;
        Assert.Equal(XnbCompression.Lzx, transcoded.InputCompression);
        Assert.Equal(XnbCompression.Lz4, transcoded.OutputCompression);
        Assert.Equal(payload.Length, transcoded.PayloadSize);
        Assert.True(transcoded.Bytes.Length < payload.Length, $"expected LZ4 ({transcoded.Bytes.Length}) smaller than the payload ({payload.Length})");

        Result<XnbHeader> header = XnbHeader.Parse(transcoded.Bytes);
        Assert.True(header.IsSuccess, header.Error);
        Assert.Equal(XnbCompression.Lz4, header.Value.Compression);
        Assert.Equal(0, header.Value.Flags & XnbFormat.FlagLzx);
        Assert.Equal((uint)transcoded.Bytes.Length, header.Value.DeclaredSize);
        Assert.Equal((uint)payload.Length, header.Value.DecompressedSize);
        Assert.Equal((byte)'w', header.Value.Platform);
        Assert.Equal(5, header.Value.Version);

        Result<byte[]> decoded = XnbPayloadDecompressor.DecompressLz4(
            transcoded.Bytes,
            XnbFormat.CompressedHeaderSize,
            transcoded.Bytes.Length - XnbFormat.CompressedHeaderSize,
            payload.Length);
        Assert.True(decoded.IsSuccess, decoded.Error);
        Assert.Equal(payload, decoded.Value);
    }

    [Fact]
    public void ToLz4_UncompressedXnb_IsReturnedUnchanged()
    {
        byte[] input = SyntheticXnb.BuildUncompressedXnb(SyntheticXnb.XnaStringReader, SyntheticXnb.StringData("already plain"));

        Result<XnbTranscodeResult> result = XnbLz4Transcoder.ToLz4(input);

        Assert.True(result.IsSuccess, result.Error);
        Assert.Equal(XnbCompression.None, result.Value.InputCompression);
        Assert.Equal(XnbCompression.None, result.Value.OutputCompression);
        Assert.Same(input, result.Value.Bytes);
    }

    [Fact]
    public void ToLz4_Lz4Input_IsReencodedAndStillDecodes()
    {
        byte[] payload = BuildStringPayload("hello hello hello hello hello hello hello hello");
        byte[] input = SyntheticXnb.BuildLz4Xnb(payload);

        Result<XnbTranscodeResult> result = XnbLz4Transcoder.ToLz4(input);

        Assert.True(result.IsSuccess, result.Error);
        Assert.Equal(XnbCompression.Lz4, result.Value.InputCompression);
        Assert.Equal(XnbCompression.Lz4, result.Value.OutputCompression);

        XnbHeader header = XnbHeader.Parse(result.Value.Bytes).Value;
        Result<byte[]> decoded = XnbPayloadDecompressor.DecompressLz4(
            result.Value.Bytes,
            header.HeaderSize,
            (int)header.DeclaredSize - header.HeaderSize,
            (int)header.DecompressedSize);
        Assert.True(decoded.IsSuccess, decoded.Error);
        Assert.Equal(payload, decoded.Value);
    }

    [Fact]
    public void ToLz4_IncompressiblePayload_FallsBackToUncompressedXnb()
    {
        byte[] random = new byte[32 * 1024];
        new Random(1234).NextBytes(random);
        byte[] payload = SyntheticXnb.BuildPayload(SyntheticXnb.XnaStringReader, random);
        byte[] input = SyntheticXnb.BuildLzxXnb(payload);

        Result<XnbTranscodeResult> result = XnbLz4Transcoder.ToLz4(input);

        Assert.True(result.IsSuccess, result.Error);
        Assert.Equal(XnbCompression.None, result.Value.OutputCompression);
        Assert.Equal(XnbFormat.MinimumHeaderSize + payload.Length, result.Value.Bytes.Length);
        XnbHeader header = XnbHeader.Parse(result.Value.Bytes).Value;
        Assert.Equal(XnbCompression.None, header.Compression);
        Assert.Equal((uint)payload.Length, header.DecompressedSize);
        Assert.Equal(payload, result.Value.Bytes[XnbFormat.MinimumHeaderSize..]);
    }

    [Fact]
    public void ToLz4_RepeatedPatternPayload_CompressesWellAndRoundTrips()
    {
        byte[] pattern = Encoding.ASCII.GetBytes("0123456789abcdef");
        byte[] payload = new byte[64 * 1024];
        for (int i = 0; i < payload.Length; i++)
        {
            payload[i] = pattern[i % pattern.Length];
        }

        // BuildLzxXnb wraps the payload in a valid (stored) LZX stream.
        byte[] input = SyntheticXnb.BuildLzxXnb(payload);

        Result<XnbTranscodeResult> result = XnbLz4Transcoder.ToLz4(input);

        Assert.True(result.IsSuccess, result.Error);
        Assert.Equal(XnbCompression.Lz4, result.Value.OutputCompression);
        Assert.True(result.Value.Bytes.Length < payload.Length / 4, $"expected strong LZ4 compression, got {result.Value.Bytes.Length} bytes for {payload.Length}");
        XnbHeader header = XnbHeader.Parse(result.Value.Bytes).Value;
        Result<byte[]> decoded = XnbPayloadDecompressor.DecompressLz4(
            result.Value.Bytes,
            header.HeaderSize,
            (int)header.DeclaredSize - header.HeaderSize,
            (int)header.DecompressedSize);
        Assert.True(decoded.IsSuccess, decoded.Error);
        Assert.Equal(payload, decoded.Value);
    }

    [Fact]
    public void ToLz4_NotAnXnb_Fails()
    {
        Result<XnbTranscodeResult> result = XnbLz4Transcoder.ToLz4([1, 2, 3, 4]);

        Assert.True(result.IsFailure);
    }

    private static byte[] BuildLz4HeaderOnlyXnb(uint decompressedSize)
    {
        byte[] xnb = new byte[20];
        xnb[0] = (byte)'X';
        xnb[1] = (byte)'N';
        xnb[2] = (byte)'B';
        xnb[3] = (byte)'w';
        xnb[4] = 5;
        xnb[5] = XnbFormat.FlagLz4;
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(xnb.AsSpan(6, 4), (uint)xnb.Length);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(xnb.AsSpan(10, 4), decompressedSize);
        return xnb;
    }

    [Fact]
    public void ToLz4_DeclaredSizeIntMaxValue_FailsWithoutAllocating()
    {
        byte[] input = BuildLz4HeaderOnlyXnb(int.MaxValue);

        Result<XnbTranscodeResult> result = XnbLz4Transcoder.ToLz4(input);

        Assert.True(result.IsFailure);
        Assert.Contains("limit", result.Error!, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ToLz4_PayloadAboveRuntimeLz4Limit_Fails()
    {
        byte[] input = BuildLz4HeaderOnlyXnb((64u * 1024 * 1024) + 1);

        Result<XnbTranscodeResult> result = XnbLz4Transcoder.ToLz4(input);

        Assert.True(result.IsFailure);
        Assert.Contains("runtime LZ4 payload limit", result.Error!, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ToLz4_IntelE8FlaggedLzxXnb_TranscodesAndRoundTrips()
    {
        byte[] payload = BuildStringPayload("intel e8 flagged xnb payload");
        byte[] input = SyntheticXnb.BuildLzxXnb(payload, intelFilesize: 0x2000);

        Result<XnbTranscodeResult> result = XnbLz4Transcoder.ToLz4(input);

        Assert.True(result.IsSuccess, result.Error);
        XnbHeader header = XnbHeader.Parse(result.Value.Bytes).Value;
        Result<byte[]> decoded = XnbPayloadDecompressor.DecompressLz4(
            result.Value.Bytes,
            header.HeaderSize,
            (int)header.DeclaredSize - header.HeaderSize,
            (int)header.DecompressedSize);
        Assert.True(decoded.IsSuccess, decoded.Error);
        Assert.Equal(payload, decoded.Value);
    }
}
