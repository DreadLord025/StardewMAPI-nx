using StardewMAPI.Nx.Gui.Core;
using Xunit;

namespace StardewMAPI.Nx.Gui.Core.Tests;

public sealed class InspectorsTests
{
    [Fact]
    public void Keys_ValidFile_ReportsPresentWithoutReturningValues()
    {
        const string secret = "00112233445566778899aabbccddeeff";
        var content = $"""
            # prod.keys dump
            header_key = {secret}
            key_area_key_application_00 = ffeeddccbbaa99887766554433221100
            key_area_key_application_01 = ffeeddccbbaa99887766554433221101
            """;

        var inspection = KeysFileInspector.Inspect(content);

        Assert.True(inspection.IsValid);
        Assert.Equal(KeysFileInspector.RequiredNames, inspection.PresentNames);
        Assert.Empty(inspection.MissingNames);
        Assert.DoesNotContain(secret, inspection.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void Keys_MissingOrMalformed_ReportsMissingNames()
    {
        Assert.Equal(["header_key", "key_area_key_application_00"], KeysFileInspector.Inspect(null).MissingNames);
        Assert.Equal(["header_key", "key_area_key_application_00"], KeysFileInspector.Inspect("").MissingNames);

        var onlyHeader = KeysFileInspector.Inspect("HEADER_KEY = 00\r\n; comment\r\n");
        Assert.False(onlyHeader.IsValid);
        Assert.Equal(["header_key"], onlyHeader.PresentNames);
        Assert.Equal(["key_area_key_application_00"], onlyHeader.MissingNames);

        var wrongGeneration = KeysFileInspector.Inspect("header_key=00\nkey_area_key_application_01=11\n");
        Assert.False(wrongGeneration.IsValid);
        Assert.Equal(["key_area_key_application_00"], wrongGeneration.MissingNames);
    }

    [Fact]
    public void Keys_DerivationForm_IsValid_AndBareNameLinesWithoutEqualsAreRejected()
    {
        const string derivation = """
            header_kek_source = 00112233445566778899aabbccddeeff
            header_key_source = ffeeddccbbaa99887766554433221100
            key_area_key_application_source = 00112233445566778899aabbccddeeff
            aes_kek_generation_source = ffeeddccbbaa99887766554433221100
            aes_key_generation_source = 00112233445566778899aabbccddeeff
            """;
        var derived = KeysFileInspector.Inspect(derivation);
        Assert.True(derived.IsValid);
        Assert.Empty(derived.MissingNames);

        var bare = KeysFileInspector.Inspect("header_key\nkey_area_key_application_00\n");
        Assert.False(bare.IsValid);
        Assert.Equal(["header_key", "key_area_key_application_00"], bare.MissingNames);

        var bareWithOneReal = KeysFileInspector.Inspect("header_key\nkey_area_key_application_00 = 00\n");
        Assert.False(bareWithOneReal.IsValid);
        Assert.Equal(["header_key"], bareWithOneReal.MissingNames);
    }

    [Fact]
    public void Jpeg_ParsesSofDimensions()
    {
        Assert.Equal((256, 256), JpegInspector.TryGetDimensions(TestIcons.Jpeg(256, 256)));
        Assert.Equal((128, 64), JpegInspector.TryGetDimensions(TestIcons.Jpeg(128, 64)));
        Assert.Equal((1920, 1080), JpegInspector.TryGetDimensions(TestIcons.Jpeg(1920, 1080)));
    }

    [Fact]
    public void Jpeg_SkipsLeadingSegmentsAndFindsProgressiveSof()
    {
        // SOI, COM segment, then SOF2 (progressive) 320x240, EOI.
        byte[] data =
        [
            0xFF, 0xD8,
            0xFF, 0xFE, 0x00, 0x06, (byte)'h', (byte)'i', 0x00, 0x00,
            0xFF, 0xC2, 0x00, 0x0B, 0x08, 0x00, 0xF0, 0x01, 0x40, 0x01, 0x01, 0x11, 0x00,
            0xFF, 0xD9,
        ];

        Assert.Equal((320, 240), JpegInspector.TryGetDimensions(data));
    }

    [Fact]
    public void Jpeg_InvalidOrTruncatedData_ReturnsNull()
    {
        Assert.Null(JpegInspector.TryGetDimensions([]));
        Assert.Null(JpegInspector.TryGetDimensions("not a jpeg"u8));
        Assert.Null(JpegInspector.TryGetDimensions([0xFF, 0xD8, 0xFF, 0xC0, 0x00, 0x11, 0x08]));
        Assert.Null(JpegInspector.TryGetDimensions([0xFF, 0xD8, 0xFF, 0xD9]));
        var trailingGarbage = TestIcons.Jpeg(256, 256).Concat(new byte[] { 0x00, 0x01 }).ToArray();
        Assert.Equal((256, 256), JpegInspector.TryGetDimensions(trailingGarbage));
    }
}
