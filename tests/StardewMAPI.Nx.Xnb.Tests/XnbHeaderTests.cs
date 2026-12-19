using Xunit;

namespace StardewMAPI.Nx.Xnb.Tests;

public sealed class XnbHeaderTests
{
    [Fact]
    public void Parse_UncompressedPcHeader_ParsesAllFields()
    {
        byte[] bytes = SyntheticXnb.BuildUncompressedXnb(
            SyntheticXnb.XnaStringReader,
            SyntheticXnb.StringData("hi"),
            platform: (byte)'w',
            version: 5,
            flags: 0x01);

        Result<XnbHeader> result = XnbHeader.Parse(bytes);

        Assert.True(result.IsSuccess, result.Error);
        XnbHeader header = result.Value;
        Assert.Equal((byte)'w', header.Platform);
        Assert.Equal("w", header.PlatformIdentifier);
        Assert.Equal("Windows (XNA / DirectX)", header.TargetGuess);
        Assert.Equal(5, header.Version);
        Assert.Equal(0x01, header.Flags);
        Assert.True(header.IsHiDef);
        Assert.False(header.IsCompressed);
        Assert.Equal(XnbCompression.None, header.Compression);
        Assert.Equal(bytes.Length, (int)header.DeclaredSize);
        Assert.Equal(bytes.Length - 10, (int)header.DecompressedSize);
        Assert.Equal(10, header.HeaderSize);
    }

    [Fact]
    public void Parse_CompressedHeaderWithBothFlags_ReportsUnknownCompression()
    {
        byte[] bytes = new byte[14];
        bytes[0] = (byte)'X';
        bytes[1] = (byte)'N';
        bytes[2] = (byte)'B';
        bytes[3] = (byte)'w';
        bytes[4] = 5;
        bytes[5] = 0xC1;
        bytes[6] = 14;

        Result<XnbHeader> result = XnbHeader.Parse(bytes);

        Assert.True(result.IsSuccess, result.Error);
        Assert.Equal(XnbCompression.Unknown, result.Value.Compression);
        Assert.Equal(14, result.Value.HeaderSize);
    }

    [Theory]
    [InlineData(0x00, "none")]
    [InlineData(0x01, "HiDef")]
    [InlineData(0x40, "LZ4")]
    [InlineData(0x41, "HiDef, LZ4")]
    [InlineData(0x81, "HiDef, LZX")]
    public void DescribeFlags_ReturnsReadableCombination(byte flags, string expected)
    {
        Assert.Equal(expected, XnbFormat.DescribeFlags(flags));
    }

    [Fact]
    public void GuessTarget_RecognizesDesktopVkAndSwitch()
    {
        Assert.Equal("DesktopVK", XnbFormat.GuessTarget((byte)'V'));
        Assert.Equal("Nintendo Switch", XnbFormat.GuessTarget((byte)'S'));
        Assert.Equal("DesktopGL", XnbFormat.GuessTarget((byte)'d'));
    }

    [Fact]
    public void Parse_InvalidMagic_Fails()
    {
        Result<XnbHeader> result = XnbHeader.Parse("NOPE"u8.ToArray());
        Assert.True(result.IsFailure);
        Assert.Contains("XNB", result.Error!, StringComparison.Ordinal);
    }

    [Fact]
    public void Parse_TruncatedHeader_Fails()
    {
        Result<XnbHeader> result = XnbHeader.Parse("XNBw\x05"u8.ToArray());
        Assert.True(result.IsFailure);
        Assert.Contains("Truncated", result.Error!, StringComparison.Ordinal);
    }

    [Fact]
    public void Parse_CompressedHeaderMissingDecompressedSize_Fails()
    {
        byte[] bytes = [(byte)'X', (byte)'N', (byte)'B', (byte)'w', 5, 0x81, 0x0E, 0x00, 0x00, 0x00, 0x00];
        Result<XnbHeader> result = XnbHeader.Parse(bytes);
        Assert.True(result.IsFailure);
        Assert.Contains("Truncated compressed", result.Error!, StringComparison.Ordinal);
    }
}
