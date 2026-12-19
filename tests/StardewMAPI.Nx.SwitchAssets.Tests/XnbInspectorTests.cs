using NUnit.Framework;

namespace StardewMAPI.Nx.SwitchAssets.Tests;

[TestFixture]
public sealed class XnbInspectorTests
{
    [Test]
    public void Inspect_UncompressedPcHeader_ParsesAllFields()
    {
        using var temp = new TempDirectory();
        byte[] bytes = TestData.CreateXnb('w', version: 5, flags: 0x01, declaredSize: 64, actualLength: 64);
        string path = temp.WriteBytes("Cursors.xnb", bytes);

        Result<XnbHeader> result = XnbInspector.Inspect(path);

        Assert.That(result.IsSuccess, Is.True, result.Error);
        XnbHeader header = result.Value;
        Assert.That(header.FilePath, Is.EqualTo(Path.GetFullPath(path)));
        Assert.That(header.ActualFileSize, Is.EqualTo(64));
        Assert.That(header.Platform, Is.EqualTo((byte)'w'));
        Assert.That(header.PlatformIdentifier, Is.EqualTo("w"));
        Assert.That(header.TargetGuess, Is.EqualTo("Windows (XNA / DirectX)"));
        Assert.That(header.Version, Is.EqualTo(5));
        Assert.That(header.Flags, Is.EqualTo(0x01));
        Assert.That(header.IsHiDef, Is.True);
        Assert.That(header.IsCompressed, Is.False);
        Assert.That(header.Compression, Is.EqualTo(XnbCompression.None));
        Assert.That(header.CompressedSize, Is.EqualTo(64));
        Assert.That(header.DecompressedSize, Is.EqualTo(64));
        Assert.That(header.DeclaredSizeMatchesFile, Is.True);
    }

    [Test]
    public void Inspect_CompressedSwitchHeader_ReportsLzxSizesWithoutDecompressing()
    {
        using var temp = new TempDirectory();
        byte[] bytes = TestData.CreateXnb(
            'S',
            version: 5,
            flags: 0x81,
            declaredSize: 50,
            decompressedSize: 4096,
            actualLength: 50);
        string path = temp.WriteBytes("Content/LooseSprites/Cursors.xnb", bytes);

        Result<XnbHeader> result = XnbInspector.Inspect(path);

        Assert.That(result.IsSuccess, Is.True, result.Error);
        XnbHeader header = result.Value;
        Assert.That(header.Platform, Is.EqualTo((byte)'S'));
        Assert.That(header.PlatformIdentifier, Is.EqualTo("S"));
        Assert.That(header.TargetGuess, Is.EqualTo("Nintendo Switch"));
        Assert.That(header.Version, Is.EqualTo(5));
        Assert.That(header.Flags, Is.EqualTo(0x81));
        Assert.That(header.IsHiDef, Is.True);
        Assert.That(header.IsCompressed, Is.True);
        Assert.That(header.Compression, Is.EqualTo(XnbCompression.Lzx));
        Assert.That(header.CompressedSize, Is.EqualTo(50));
        Assert.That(header.DecompressedSize, Is.EqualTo(4096));
        Assert.That(header.ActualFileSize, Is.EqualTo(50));
        Assert.That(header.DeclaredSizeMatchesFile, Is.True);
    }

    [Test]
    public void Inspect_Lz4AndUnknownCompressionFlags_AreDistinguished()
    {
        byte[] lz4Bytes = TestData.CreateXnb('w', version: 5, flags: 0x40, declaredSize: 30, decompressedSize: 200);
        Result<XnbHeader> lz4Result = XnbInspector.Inspect(lz4Bytes);

        Assert.That(lz4Result.IsSuccess, Is.True, lz4Result.Error);
        Assert.That(lz4Result.Value.Compression, Is.EqualTo(XnbCompression.Lz4));
        Assert.That(lz4Result.Value.IsCompressed, Is.True);
        Assert.That(lz4Result.Value.IsHiDef, Is.False);
        Assert.That(lz4Result.Value.CompressedSize, Is.EqualTo(30));
        Assert.That(lz4Result.Value.DecompressedSize, Is.EqualTo(200));

        byte[] unknownBytes = TestData.CreateXnb('S', version: 5, flags: 0xC0, declaredSize: 40, decompressedSize: 300);
        Result<XnbHeader> unknownResult = XnbInspector.Inspect(unknownBytes, "unknown.xnb", actualFileSize: 40);

        Assert.That(unknownResult.IsSuccess, Is.True, unknownResult.Error);
        Assert.That(unknownResult.Value.Compression, Is.EqualTo(XnbCompression.Unknown));
        Assert.That(unknownResult.Value.IsCompressed, Is.True);
        Assert.That(unknownResult.Value.CompressedSize, Is.EqualTo(40));
        Assert.That(unknownResult.Value.DecompressedSize, Is.EqualTo(300));
    }

    [Test]
    public void Inspect_DeclaredSizeMismatch_StillParsesAndFlagsMismatch()
    {
        using var temp = new TempDirectory();
        byte[] bytes = TestData.CreateXnb(
            'S',
            version: 5,
            flags: 0x80,
            declaredSize: 100,
            decompressedSize: 500,
            actualLength: 40);
        string path = temp.WriteBytes("truncated-body.xnb", bytes);

        Result<XnbHeader> result = XnbInspector.Inspect(path);

        Assert.That(result.IsSuccess, Is.True, result.Error);
        Assert.That(result.Value.ActualFileSize, Is.EqualTo(40));
        Assert.That(result.Value.CompressedSize, Is.EqualTo(100));
        Assert.That(result.Value.DecompressedSize, Is.EqualTo(500));
        Assert.That(result.Value.DeclaredSizeMatchesFile, Is.False);
    }

    [Test]
    public void Inspect_PcAndSwitchHeaders_ExposeCompressionDifference()
    {
        using var temp = new TempDirectory();
        string pcPath = temp.WriteBytes(
            "pc.xnb",
            TestData.CreateXnb('w', version: 5, flags: 0x01, declaredSize: 4000, actualLength: 4000));
        string switchPath = temp.WriteBytes(
            "switch.xnb",
            TestData.CreateXnb('S', version: 5, flags: 0x81, declaredSize: 900, decompressedSize: 3900, actualLength: 900));

        XnbHeader pc = XnbInspector.Inspect(pcPath).Value;
        XnbHeader sw = XnbInspector.Inspect(switchPath).Value;

        Assert.That(pc.TargetGuess, Is.EqualTo("Windows (XNA / DirectX)"));
        Assert.That(pc.Compression, Is.EqualTo(XnbCompression.None));
        Assert.That(pc.CompressedSize, Is.EqualTo(pc.DecompressedSize));

        Assert.That(sw.TargetGuess, Is.EqualTo("Nintendo Switch"));
        Assert.That(sw.Compression, Is.EqualTo(XnbCompression.Lzx));
        Assert.That(sw.CompressedSize, Is.LessThan(sw.DecompressedSize));
        Assert.That(sw.DeclaredSizeMatchesFile, Is.True);
    }

    [Test]
    public void Inspect_InvalidOrTruncatedHeaders_ReturnFailure()
    {
        using var temp = new TempDirectory();

        string badMagic = temp.WriteBytes("bad-magic.xnb", "NOTXNB-data-that-is-long-enough"u8.ToArray());
        Result<XnbHeader> badMagicResult = XnbInspector.Inspect(badMagic);
        Assert.That(badMagicResult.IsFailure, Is.True);
        Assert.That(badMagicResult.Error, Does.Contain("magic"));

        string tooShort = temp.WriteBytes("short.xnb", [(byte)'X', (byte)'N', (byte)'B', (byte)'w']);
        Assert.That(XnbInspector.Inspect(tooShort).IsFailure, Is.True);

        byte[] truncatedUncompressed = [(byte)'X', (byte)'N', (byte)'B', (byte)'w', 5, 0x01];
        Assert.That(XnbInspector.Inspect(truncatedUncompressed).IsFailure, Is.True);

        byte[] truncatedCompressed = TestData.CreateXnb('S', 5, 0x80, declaredSize: 30, actualLength: 10);
        Result<XnbHeader> truncatedCompressedResult = XnbInspector.Inspect(truncatedCompressed);
        Assert.That(truncatedCompressedResult.IsFailure, Is.True);
        Assert.That(truncatedCompressedResult.Error, Does.Contain("Truncated compressed XNB header"));

        string empty = temp.WriteBytes("empty.xnb", []);
        Assert.That(XnbInspector.Inspect(empty).IsFailure, Is.True);

        Assert.That(XnbInspector.Inspect(temp.GetPath("missing.xnb")).IsFailure, Is.True);
        Assert.That(XnbInspector.Inspect("  ").IsFailure, Is.True);
    }

    [TestCase((byte)'w', "Windows (XNA / DirectX)")]
    [TestCase((byte)'S', "Nintendo Switch")]
    [TestCase((byte)'V', "DesktopVK")]
    [TestCase((byte)'U', "Nintendo Switch 2")]
    [TestCase((byte)'x', "Xbox 360")]
    public void GuessTarget_MapsKnownPlatformBytes(byte platform, string expected)
    {
        Assert.That(XnbInspector.GuessTarget(platform), Is.EqualTo(expected));
    }

    [Test]
    public void GuessTarget_UnknownPlatformByte_IsReportedAsHex()
    {
        Assert.That(XnbInspector.GuessTarget((byte)'?'), Is.EqualTo("Unknown (0x3F)"));
        Assert.That(XnbInspector.GuessTarget(0x00), Is.EqualTo("Unknown (0x00)"));
    }
}
