using System.Diagnostics;
using System.IO.Compression;
using Microsoft.Xna.Framework;
using Xunit;

namespace StardewMAPI.Nx.ModContent.Tests;

public sealed class PngDecoderTests
{
    private sealed record Family(
        string Name,
        int ColorType,
        int BitDepth,
        byte[]? Palette,
        byte[]? Trns,
        Func<int, int, ushort[]> Samples);

    private const int Width = 17;
    private const int Height = 11;

    private static readonly Family[] Families = CreateFamilies();

    public static IEnumerable<object[]> Cases()
    {
        for (int f = 0; f < Families.Length; f++)
        {
            foreach (bool interlace in new[] { false, true })
            {
                foreach (int filter in new[] { -1, 0, 1, 2, 3, 4 })
                {
                    yield return [f, interlace, filter];
                }
            }
        }
    }

    [Fact]
    public void Premultiply_MatchesSkiaFormulaForAllPairsAndKnownValues()
    {
        // Hand-computed reference values (verified against libSkiaSharp SKPMColor.PreMultiply for all 65536 pairs).
        Assert.Equal(100, Premul(200, 128));
        Assert.Equal(50, Premul(100, 128));
        Assert.Equal(25, Premul(50, 128));
        Assert.Equal(253, Premul(254, 254));
        Assert.Equal(1, Premul(255, 1));
        Assert.Equal(1, Premul(1, 255));
        Assert.Equal(0, Premul(10, 0));
        Assert.Equal(255, Premul(255, 255));

        for (int v = 0; v < 256; v++)
        {
            for (int a = 0; a < 256; a++)
            {
                int product = (v * a) + 128;
                int expected = (product + (product >> 8)) >> 8;
                byte actual = Premul((byte)v, (byte)a);
                if (actual != expected)
                {
                    Assert.Fail($"Premultiply({v},{a}) = {actual}, expected {expected}");
                }
            }
        }
    }

    [Fact]
    public void DecodePng_Rgba8_ReturnsPremultipliedPixelsInRowMajorOrder()
    {
        (byte R, byte G, byte B, byte A)[] source =
        [
            (255, 0, 0, 255), (200, 100, 50, 128), (10, 20, 30, 0),
            (254, 254, 254, 254), (1, 2, 3, 1), (0, 255, 0, 64),
        ];
        var image = new PngTestImage
        {
            Width = 3,
            Height = 2,
            ColorType = 6,
            BitDepth = 8,
            Samples = (x, y) => [source[(y * 3) + x].R, source[(y * 3) + x].G, source[(y * 3) + x].B, source[(y * 3) + x].A],
        };

        Color[] pixels = ModContentImages.DecodePng(PngTestEncoder.Encode(image), out int width, out int height);

        Assert.Equal(3, width);
        Assert.Equal(2, height);
        Color[] expected =
        [
            new(255, 0, 0, 255),
            new(100, 50, 25, 128),
            new(0, 0, 0, 0),
            new(253, 253, 253, 254),
            new(0, 0, 0, 1),
            new(0, 64, 0, 64),
        ];
        AssertPixelsEqual(expected, pixels);
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void DecodePng_MatchesReferenceConversion_ForAllColorTypesDepthsFiltersAndInterlace(int familyIndex, bool interlace, int filter)
    {
        Family family = Families[familyIndex];
        var image = new PngTestImage
        {
            Width = Width,
            Height = Height,
            ColorType = family.ColorType,
            BitDepth = family.BitDepth,
            Interlace = interlace,
            Palette = family.Palette,
            Trns = family.Trns,
            Filter = filter,
            Samples = family.Samples,
        };
        byte[] png = PngTestEncoder.Encode(image);

        Color[] pixels = ModContentImages.DecodePng(png, out int width, out int height);

        Assert.Equal(Width, width);
        Assert.Equal(Height, height);
        Assert.Equal(Width * Height, pixels.Length);
        var expected = new Color[Width * Height];
        for (int y = 0; y < Height; y++)
        {
            for (int x = 0; x < Width; x++)
            {
                expected[(y * Width) + x] = ExpectedColor(family, x, y);
            }
        }

        AssertPixelsEqual(expected, pixels, $"{family.Name} interlace={interlace} filter={filter}");
    }

    [Theory]
    [InlineData(0)] // rgba8
    [InlineData(2)] // rgb8 + tRNS
    [InlineData(6)] // gray8
    [InlineData(11)] // palette1
    [InlineData(16)] // palette8 + tRNS
    [InlineData(17)] // gray+alpha 8
    [InlineData(19)] // rgb16
    [InlineData(21)] // rgba16
    public void DecodePng_InterlacedEqualsNonInterlaced(int familyIndex)
    {
        Family family = Families[familyIndex];
        byte[] Encode(bool interlace) => PngTestEncoder.Encode(new PngTestImage
        {
            Width = Width,
            Height = Height,
            ColorType = family.ColorType,
            BitDepth = family.BitDepth,
            Interlace = interlace,
            Palette = family.Palette,
            Trns = family.Trns,
            Filter = -1,
            Samples = family.Samples,
        });

        Color[] progressive = ModContentImages.DecodePng(Encode(false), out _, out _);
        Color[] interlaced = ModContentImages.DecodePng(Encode(true), out _, out _);
        AssertPixelsEqual(progressive, interlaced, family.Name);
    }

    [Fact]
    public void DecodePng_MultipleIdatChunksAndTrailingGarbage_AreHandled()
    {
        var image = new PngTestImage { Width = 9, Height = 7, ColorType = 6, BitDepth = 8, TrailingGarbage = true, Samples = (x, y) => [(byte)(x * 20), (byte)(y * 30), (byte)(x + y), (byte)(x * y * 3)] };
        byte[] png = PngTestEncoder.Encode(image);

        Color[] pixels = ModContentImages.DecodePng(png, out int width, out int height);

        Assert.Equal(9, width);
        Assert.Equal(7, height);
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                Assert.Equal(ExpectedColor(image, x, y), pixels[(y * width) + x]);
            }
        }
    }

    [Fact]
    public void DecodePng_AncillaryChunksAfterIhdr_AreIgnored()
    {
        var image = new PngTestImage { Width = 4, Height = 3, ColorType = 0, BitDepth = 8, Samples = (x, y) => [(ushort)((x * 40 + y * 10) & 255)] };
        byte[] png = PngTestEncoder.Encode(image);

        byte[] withText = PngTestEncoder.InsertChunkAfterIhdr(png, "tEXt", "Comment\0hello"u8.ToArray());
        byte[] withGama = PngTestEncoder.InsertChunkAfterIhdr(withText, "gAMA", [0, 0, 0xB1, 0x8F]);
        byte[] withSrgb = PngTestEncoder.InsertChunkAfterIhdr(withGama, "sRGB", [0]);

        Color[] pixels = ModContentImages.DecodePng(withSrgb, out int width, out int height);

        Assert.Equal(4, width);
        Assert.Equal(3, height);
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                byte gray = (byte)((x * 40 + y * 10) & 255);
                Assert.Equal(P(gray, gray, gray, 255), pixels[(y * width) + x]);
            }
        }
    }

    [Fact]
    public void DecodePng_StoredDeflateBlocks_MatchCompressedDecode()
    {
        static PngTestImage Make(CompressionLevel level) => new()
        {
            Width = 64,
            Height = 32,
            ColorType = 6,
            BitDepth = 8,
            Filter = -1,
            Compression = level,
            Samples = (x, y) => [(byte)(x * 4), (byte)(y * 8), (byte)(x ^ y * 3), (byte)((x + y) * 5)],
        };

        Color[] compressed = ModContentImages.DecodePng(PngTestEncoder.Encode(Make(CompressionLevel.Optimal)), out int cw, out int ch);
        Color[] stored = ModContentImages.DecodePng(PngTestEncoder.Encode(Make(CompressionLevel.NoCompression)), out int sw, out int sh);

        Assert.Equal(64, cw);
        Assert.Equal(32, ch);
        Assert.Equal(cw, sw);
        Assert.Equal(ch, sh);
        AssertPixelsEqual(compressed, stored);
    }

    [Fact]
    public void DecodePng_LargeRgbaImage_MatchesExpectedPixels_WithinPerformanceBudget()
    {
        const int size = 512;
        var image = new PngTestImage
        {
            Width = size,
            Height = size,
            ColorType = 6,
            BitDepth = 8,
            Samples = (x, y) => [(byte)(x ^ y), (byte)(x * 3), (byte)(y * 5), (byte)((x + y) & 255)],
        };
        byte[] png = PngTestEncoder.Encode(image);

        var stopwatch = Stopwatch.StartNew();
        Color[] pixels = ModContentImages.DecodePng(png, out int width, out int height);
        stopwatch.Stop();

        Assert.Equal(size, width);
        Assert.Equal(size, height);
        Assert.Equal(size * size, pixels.Length);
        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                Color expected = ExpectedColor(image, x, y);
                Color actual = pixels[(y * size) + x];
                if (actual != expected)
                {
                    Assert.Fail($"pixel mismatch at ({x},{y}): actual {actual} expected {expected}");
                }
            }
        }

        // Generous host budget (desktop .NET decodes this in well under a second); catches accidental quadratic paths.
        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(10), $"512x512 decode took {stopwatch.Elapsed}");
    }

    [Theory]
    [MemberData(nameof(InvalidCases))]
    public void DecodePng_InvalidOrUnsupportedData_ThrowsClearInvalidDataException(string name, byte[] png, string expectedMessagePart)
    {
        InvalidDataException ex = Assert.Throws<InvalidDataException>(() => ModContentImages.DecodePng(png, out _, out _));
        Assert.Contains(expectedMessagePart, ex.Message, StringComparison.Ordinal);
        Assert.True(ex.Message.StartsWith("PNG: ", StringComparison.Ordinal), $"{name}: message should start with 'PNG: ' (was '{ex.Message}')");
    }

    public static IEnumerable<object[]> InvalidCases()
    {
        byte[] valid = PngTestEncoder.Encode(new PngTestImage { Width = 2, Height = 2, ColorType = 0, BitDepth = 8, Samples = (x, y) => [(ushort)((x + y) * 50)] });
        byte[] onePixelGray = PngTestEncoder.Zlib([0, 128]);
        byte[] valid1x1 = PngTestEncoder.BuildCustom(1, 1, 8, 0, 0, null, null, onePixelGray);
        byte[] badAdler = (byte[])onePixelGray.Clone();
        badAdler[^1] ^= 0xFF;
        byte[] corruptIdat = PngTestEncoder.Encode(new PngTestImage { Width = 2, Height = 2, ColorType = 0, BitDepth = 8, CorruptIdatCrc = true, Samples = (x, y) => [(ushort)((x + y) * 50)] });
        byte[] flippedIendCrc = (byte[])valid1x1.Clone();
        flippedIendCrc[^1] ^= 0x01;

        byte[] fdictZlib = new byte[6];
        fdictZlib[0] = 0x78;
        for (int flg = 0; flg < 256; flg++)
        {
            if (((0x78 << 8) | flg) % 31 == 0 && (flg & 0x20) != 0)
            {
                fdictZlib[1] = (byte)flg;
                fdictZlib[2] = 0x00;
                fdictZlib[3] = 0x00;
                fdictZlib[4] = 0x00;
                fdictZlib[5] = 0x00;
                break;
            }
        }

        yield return new object[] { "empty", Array.Empty<byte>(), "invalid file signature" };
        yield return new object[] { "bad signature", "not a png at all"u8.ToArray(), "invalid file signature" };
        yield return new object[] { "truncated signature", new byte[] { 0x89, 0x50, 0x4E, 0x47 }, "invalid file signature" };
        yield return new object[] { "truncated chunk header", valid[..12], "truncated chunk"};
        yield return new object[] { "truncated chunk data", valid[..^6], "truncated chunk"};
        yield return new object[] { "missing IEND", valid[..^12], "missing IEND"};
        yield return new object[] { "corrupt IDAT CRC", corruptIdat, "CRC mismatch in 'IDAT' chunk"};
        yield return new object[] { "corrupt IEND CRC", flippedIendCrc, "CRC mismatch in 'IEND' chunk"};
        yield return new object[] { "unknown critical chunk", PngTestEncoder.InsertChunkAfterIhdr(valid1x1, "ABCD", []), "unsupported critical chunk 'ABCD'"};
        yield return new object[] { "unsupported color type", PngTestEncoder.BuildCustom(1, 1, 8, 1, 0, null, null, onePixelGray), "unsupported color type 1 with bit depth 8"};
        yield return new object[] { "unsupported bit depth", PngTestEncoder.BuildCustom(1, 1, 4, 2, 0, null, null, onePixelGray), "unsupported color type 2 with bit depth 4"};
        yield return new object[] { "unsupported compression", PngTestEncoder.BuildCustom(1, 1, 8, 0, 0, null, null, onePixelGray, compression: 1), "unsupported compression method 1"};
        yield return new object[] { "unsupported filter method", PngTestEncoder.BuildCustom(1, 1, 8, 0, 0, null, null, onePixelGray, filter: 1), "unsupported filter method 1"};
        yield return new object[] { "unsupported interlace", PngTestEncoder.BuildCustom(1, 1, 8, 0, 2, null, null, onePixelGray), "unsupported interlace method 2"};
        yield return new object[] { "zero dimension", PngTestEncoder.BuildCustom(0, 1, 8, 0, 0, null, null, onePixelGray), "invalid or unsupported image dimensions"};
        yield return new object[] { "oversized dimension", PngTestEncoder.BuildCustom(70000, 1, 8, 0, 0, null, null, onePixelGray), "invalid or unsupported image dimensions"};
        yield return new object[] { "too many pixels", PngTestEncoder.BuildCustom(65535, 1025, 8, 0, 0, null, null, onePixelGray), "exceeds the supported"};
        yield return new object[] { "missing PLTE", PngTestEncoder.BuildCustom(1, 1, 8, 3, 0, null, null, PngTestEncoder.Zlib([0, 0])), "no PLTE chunk"};
        yield return new object[] { "palette index out of range", PngTestEncoder.BuildCustom(1, 1, 8, 3, 0, [1, 2, 3], null, PngTestEncoder.Zlib([0, 1])), "palette index 1 is out of range"};
        yield return new object[] { "bad scanline filter", PngTestEncoder.BuildCustom(1, 1, 8, 0, 0, null, null, PngTestEncoder.Zlib([5, 128])), "unknown scanline filter type 5"};
        yield return new object[] { "empty IDAT", PngTestEncoder.BuildCustom(1, 1, 8, 0, 0, null, null, []), "missing or too short"};
        yield return new object[] { "short zlib stream", PngTestEncoder.BuildCustom(1, 1, 8, 0, 0, null, null, onePixelGray[..3]), "missing or too short"};
        yield return new object[] { "truncated zlib stream", PngTestEncoder.BuildCustom(1, 1, 8, 0, 0, null, null, onePixelGray[..8]), "unexpected end of compressed image data"};
        yield return new object[] { "bad zlib method", PngTestEncoder.BuildCustom(1, 1, 8, 0, 0, null, null, [0x77, 0x9C, 0, 0, 0, 0]), "unsupported zlib compression method 7"};
        yield return new object[] { "zlib preset dictionary", PngTestEncoder.BuildCustom(1, 1, 8, 0, 0, null, null, fdictZlib), "preset dictionary is not supported"};
        yield return new object[] { "bad adler32", PngTestEncoder.BuildCustom(1, 1, 8, 0, 0, null, null, badAdler), "Adler-32 checksum mismatch"};
        yield return new object[] { "invalid deflate block type", PngTestEncoder.BuildCustom(1, 1, 8, 0, 0, null, null, [0x78, 0x9C, 0x07, 0, 0, 0, 0, 0]), "invalid deflate block type 3"};
        yield return new object[] { "decompressed too small", PngTestEncoder.BuildCustom(2, 1, 8, 0, 0, null, null, PngTestEncoder.Zlib([0, 10])), "does not match the expected"};
        yield return new object[] { "decompressed too large", PngTestEncoder.BuildCustom(1, 1, 8, 0, 0, null, null, PngTestEncoder.Zlib([0, 10, 1, 2, 3, 4])), "larger than expected"};
    }

    [Fact]
    public void DecodePng_HugeMalformedHeader_IsRejectedWithBoundedAllocation()
    {
        // 8192x8192 16-bit RGBA = 64M pixels / 512 MiB raw; tiny invalid IDAT payload.
        byte[] png = PngTestEncoder.BuildCustom(8192, 8192, 16, 6, 0, null, null, PngTestEncoder.Zlib([0]));

        long before = GC.GetAllocatedBytesForCurrentThread();
        InvalidDataException ex = Assert.Throws<InvalidDataException>(() => ModContentImages.DecodePng(png, out _, out _));
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Contains("limit", ex.Message, StringComparison.Ordinal);
        Assert.True(allocated < 1024 * 1024, $"rejecting a malformed huge PNG allocated {allocated} bytes");
    }

    [Fact]
    public void DecodePng_MaxPixelRgba16_IsRejectedByWorkingSetBudget()
    {
        // 4096x4096 RGBA8 is exactly MaxPixels but needs 64 MiB RGBA + 64 MiB raw scanlines (> 96 MiB budget).
        byte[] png = PngTestEncoder.BuildCustom(4096, 4096, 8, 6, 0, null, null, PngTestEncoder.Zlib([0]));

        InvalidDataException ex = Assert.Throws<InvalidDataException>(() => ModContentImages.DecodePng(png, out _, out _));

        Assert.Contains("working-set limit", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void DecodeImage_WebpWithoutNativeBridge_ThrowsInvalidDataException()
    {
        byte[] webp = [(byte)'R', (byte)'I', (byte)'F', (byte)'F', 12, 0, 0, 0, (byte)'W', (byte)'E', (byte)'B', (byte)'P', (byte)'V', (byte)'P', (byte)'8', (byte)'L'];

        Assert.Throws<InvalidDataException>(() => ModContentImages.DecodeImage(webp, out _, out _));

        string path = Path.Combine(Path.GetTempPath(), "stmapi-webp-" + Guid.NewGuid().ToString("N") + ".png");
        try
        {
            File.WriteAllBytes(path, webp);
            InvalidDataException ex = Assert.Throws<InvalidDataException>(() => ModContentImages.LoadRawImageData(new FileInfo(path), out _, out _));
            Assert.Contains("valid PNG image", ex.Message, StringComparison.Ordinal);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void LoadRawImageData_ValidFile_DecodesLikeDecodePng()
    {
        var image = new PngTestImage { Width = 6, Height = 5, ColorType = 6, BitDepth = 8, Samples = (x, y) => [(byte)(x * 40), (byte)(y * 50), (byte)(x + y), (byte)((x * 3 + y * 7) * 8)] };
        byte[] png = PngTestEncoder.Encode(image);
        string directory = Path.Combine(Path.GetTempPath(), "StardewMAPI.Nx.ModContent.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            string path = Path.Combine(directory, "image.png");
            File.WriteAllBytes(path, png);

            Color[] pixels = ModContentImages.LoadRawImageData(new FileInfo(path), out int width, out int height);

            Assert.Equal(6, width);
            Assert.Equal(5, height);
            AssertPixelsEqual(ModContentImages.DecodePng(png, out _, out _), pixels);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void LoadRawImageData_InvalidPng_ThrowsSmapiCompatibleInvalidDataException()
    {
        string directory = Path.Combine(Path.GetTempPath(), "StardewMAPI.Nx.ModContent.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            string path = Path.Combine(directory, "broken.png");
            File.WriteAllBytes(path, "definitely not a png"u8.ToArray());

            InvalidDataException ex = Assert.Throws<InvalidDataException>(() => ModContentImages.LoadRawImageData(new FileInfo(path), out _, out _));

            Assert.Equal($"Failed to load {path}. This doesn't seem to be a valid PNG image.", ex.Message);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void LoadRawImageData_MissingFile_ThrowsFileNotFound()
    {
        string path = Path.Combine(Path.GetTempPath(), "StardewMAPI.Nx.ModContent.Tests", Guid.NewGuid().ToString("N") + ".png");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        Assert.Throws<FileNotFoundException>(() => ModContentImages.LoadRawImageData(new FileInfo(path), out _, out _));
    }

    [Fact]
    public void LoadRawImageData_NullFile_ThrowsArgumentNullException()
    {
        Assert.Throws<ArgumentNullException>(() => ModContentImages.LoadRawImageData(null!, out _, out _));
    }

    [Fact]
    public void DecodePng_HugeIdatForTinyImage_IsRejectedWithBoundedAllocation()
    {
        // 1x1 image with a 1 MiB IDAT (far above the ~64 KiB compressed limit for a 1x1 image).
        byte[] largeIdat = new byte[1024 * 1024];
        Array.Fill(largeIdat, (byte)0xAA);
        byte[] png = PngTestEncoder.BuildCustom(1, 1, 8, 6, 0, null, null, largeIdat);

        long before = GC.GetAllocatedBytesForCurrentThread();
        InvalidDataException ex = Assert.Throws<InvalidDataException>(() => ModContentImages.DecodePng(png, out _, out _));
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Contains("limit", ex.Message, StringComparison.Ordinal);
        Assert.True(allocated < 256 * 1024, $"rejecting a huge-IDAT PNG allocated {allocated} bytes");
    }

    [Fact]
    public void LoadRawImageData_OversizedFile_IsRejectedBeforeReading()
    {
        string path = Path.Combine(Path.GetTempPath(), "stmapi-oversized-" + Guid.NewGuid().ToString("N") + ".png");
        try
        {
            using (FileStream file = File.Create(path))
            {
                file.SetLength(PngDecoder.MaxInputBytes + 1L);
            }

            long before = GC.GetAllocatedBytesForCurrentThread();
            InvalidDataException ex = Assert.Throws<InvalidDataException>(() => ModContentImages.LoadRawImageData(new FileInfo(path), out _, out _));
            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

            Assert.Contains("valid PNG image", ex.Message, StringComparison.Ordinal);
            Assert.True(allocated < 256 * 1024, $"rejecting an oversized PNG file allocated {allocated} bytes");
        }
        finally
        {
            try { File.Delete(path); } catch { }
        }
    }

    [Fact]
    public void ColorTypeMatrix_CoversAllFamiliesUniquely()
    {
        Assert.Equal(Families.Length, Families.Select(f => f.Name).Distinct(StringComparer.Ordinal).Count());
        Assert.True(Families.Length >= 18, $"expected the full color-type matrix, found {Families.Length} families");
    }

    private static Family[] CreateFamilies()
    {
        static ushort[] Rgba(int x, int y)
        {
            int alpha = x == 0 && y == 0 ? 0 : (x * 29 + y * 53) & 255;
            return [(ushort)((x * 37 + y * 11) & 255), (ushort)((x * 13 + y * 57 + 7) & 255), (ushort)((255 - x * 7 - y * 3) & 255), (ushort)alpha];
        }

        static ushort[] Rgb(int x, int y) => [(ushort)((x * 20) & 255), (ushort)((y * 25) & 255), (ushort)(((x + y) * 9) & 255)];
        static ushort[] Gray16(int x, int y) => [(ushort)((x * 4099 + y * 1009) & 0xFFFF)];

        byte[] palette16 = new byte[16 * 3];
        for (int i = 0; i < 16; i++)
        {
            palette16[i * 3] = (byte)(i * 16);
            palette16[i * 3 + 1] = (byte)(255 - (i * 13));
            palette16[i * 3 + 2] = (byte)((i * 37) & 255);
        }

        byte[] palette256 = new byte[256 * 3];
        for (int i = 0; i < 256; i++)
        {
            palette256[i * 3] = (byte)i;
            palette256[i * 3 + 1] = (byte)(i * 3);
            palette256[i * 3 + 2] = (byte)(255 - i);
        }

        byte[] palette1 = [10, 20, 30, 200, 150, 100];
        byte[] palette2 = [1, 2, 3, 4, 5, 6, 7, 8, 9, 250, 240, 230];
        byte[] palette4 = palette16[..(16 * 3)];
        byte[] trnsPalette4 = [0, 64, 128, 255, 10, 200, 255, 0];
        byte[] trnsPalette8 = new byte[100];
        for (int i = 0; i < trnsPalette8.Length; i++)
        {
            trnsPalette8[i] = (byte)((i * 11) & 255);
        }

        return
        [
            new("rgba8", 6, 8, null, null, Rgba),
            new("rgb8", 2, 8, null, null, Rgb),
            new("rgb8+trns", 2, 8, null, [0, 20, 0, 50, 0, 18], (x, y) => x == 1 && y == 2 ? new ushort[] { 20, 50, 18 } : Rgb(x, y)),
            new("gray1", 0, 1, null, null, (x, y) => [(ushort)((x + (y * 3)) & 1)]),
            new("gray2", 0, 2, null, null, (x, y) => [(ushort)((x + (y * 3)) & 3)]),
            new("gray4", 0, 4, null, null, (x, y) => [(ushort)((x + (y * 3)) & 15)]),
            new("gray8", 0, 8, null, null, (x, y) => [(ushort)((x * 15 + y * 17) & 255)]),
            new("gray16", 0, 16, null, null, Gray16),
            new("gray1+trns", 0, 1, null, [0, 1], (x, y) => [(ushort)((x + (y * 3)) & 1)]),
            new("gray8+trns", 0, 8, null, [0, 0x22], (x, y) => x == 2 && y == 3 ? new ushort[] { 0x22 } : new ushort[] { (ushort)((x * 15 + y * 17) & 255) }),
            new("gray16+trns", 0, 16, null, [0x10, 0x00], (x, y) => x == 1 && y == 1 ? new ushort[] { 0x1000 } : Gray16(x, y)),
            new("palette1", 3, 1, palette1, null, (x, y) => [(ushort)((x * 3 + y * 5) & 1)]),
            new("palette2", 3, 2, palette2, null, (x, y) => [(ushort)((x * 3 + y * 5) & 3)]),
            new("palette4", 3, 4, palette4, null, (x, y) => [(ushort)((x * 3 + y * 5) & 15)]),
            new("palette4+trns", 3, 4, palette16, trnsPalette4, (x, y) => [(ushort)((x * 3 + y * 5) & 15)]),
            new("palette8", 3, 8, palette256, null, (x, y) => [(ushort)((x * 13 + y * 29) & 255)]),
            new("palette8+trns", 3, 8, palette256, trnsPalette8, (x, y) => [(ushort)((x * 13 + y * 29) & 255)]),
            new("grayalpha8", 4, 8, null, null, (x, y) => [(ushort)((x * 15 + y * 17) & 255), (ushort)((x * 23 + y * 41) & 255)]),
            new("grayalpha16", 4, 16, null, null, (x, y) => [Gray16(x, y)[0], (ushort)((x * 4369 + y * 257) & 0xFFFF)]),
            new("rgb16", 2, 16, null, null, (x, y) => [Gray16(x, y)[0], (ushort)((x * 4097) & 0xFFFF), (ushort)((y * 7001) & 0xFFFF)]),
            new("rgb16+trns", 2, 16, null, [0x10, 0x00, 0, 0, 0, 0], (x, y) => x == 1 && y == 1 ? new ushort[] { 0x1000, 0, 0 } : new ushort[] { (ushort)(Gray16(x, y)[0] | 0x0100), (ushort)((x * 4097) | 0x0200), (ushort)((y * 7001) | 0x0300) }),
            new("rgba16", 6, 16, null, null, (x, y) => [Gray16(x, y)[0], (ushort)((x * 4097) & 0xFFFF), (ushort)((y * 7001) & 0xFFFF), (ushort)((x * 4369 + y * 257) & 0xFFFF)]),
        ];
    }

    private static Color ExpectedColor(Family family, int x, int y)
    {
        ushort[] s = family.Samples(x, y);
        int depth = family.BitDepth;
        switch (family.ColorType)
        {
            case 6:
                return depth == 8 ? P((byte)s[0], (byte)s[1], (byte)s[2], (byte)s[3]) : P(Hi(s[0]), Hi(s[1]), Hi(s[2]), Hi(s[3]));
            case 2:
                {
                    byte a = 255;
                    if (family.Trns is not null && s[0] == U16(family.Trns, 0) && s[1] == U16(family.Trns, 2) && s[2] == U16(family.Trns, 4))
                    {
                        a = 0;
                    }

                    return depth == 8 ? P((byte)s[0], (byte)s[1], (byte)s[2], a) : P(Hi(s[0]), Hi(s[1]), Hi(s[2]), a);
                }

            case 0:
                {
                    int v = s[0];
                    int trns = family.Trns is null ? -1 : U16(family.Trns, 0);
                    byte a = v == trns ? (byte)0 : (byte)255;
                    byte g = depth switch
                    {
                        1 => v != 0 ? (byte)255 : (byte)0,
                        2 => (byte)(v * 85),
                        4 => (byte)(v * 17),
                        8 => (byte)v,
                        _ => (byte)Hi(v),
                    };
                    return P(g, g, g, a);
                }

            case 4:
                return depth == 8 ? P((byte)s[0], (byte)s[0], (byte)s[0], (byte)s[1]) : P(Hi(s[0]), Hi(s[0]), Hi(s[0]), Hi(s[1]));

            case 3:
                {
                    int index = s[0];
                    byte[] palette = family.Palette!;
                    byte r = palette[index * 3];
                    byte g = palette[(index * 3) + 1];
                    byte b = palette[(index * 3) + 2];
                    byte a = family.Trns is not null && index < family.Trns.Length ? family.Trns[index] : (byte)255;
                    return P(r, g, b, a);
                }

            default:
                throw new InvalidOperationException($"Unhandled color type {family.ColorType}.");
        }
    }

    private static Color ExpectedColor(PngTestImage image, int x, int y)
    {
        ushort[] s = image.Samples(x, y);
        return image.ColorType switch
        {
            6 => P((byte)s[0], (byte)s[1], (byte)s[2], (byte)s[3]),
            _ => throw new InvalidOperationException($"Unhandled color type {image.ColorType}."),
        };
    }

    private static int Hi(int value) => value >> 8;

    private static int U16(byte[] data, int offset) => (data[offset] << 8) | data[offset + 1];

    private static byte Premul(byte value, byte alpha)
    {
        int product = (value * alpha) + 128;
        return (byte)((product + (product >> 8)) >> 8);
    }

    private static Color P(int r, int g, int b, int a) => new(Premul((byte)r, (byte)a), Premul((byte)g, (byte)a), Premul((byte)b, (byte)a), (byte)a);

    private static void AssertPixelsEqual(Color[] expected, Color[] actual, string? context = null)
    {
        Assert.Equal(expected.Length, actual.Length);
        for (int i = 0; i < expected.Length; i++)
        {
            if (actual[i] != expected[i])
            {
                Assert.Fail($"{context ?? "pixels"} mismatch at index {i}: actual {actual[i]} expected {expected[i]}");
            }
        }
    }
}

