using System.Buffers.Binary;
using System.IO.Compression;

namespace StardewMAPI.Nx.ModContent.Tests;

/// <summary>
/// Minimal PNG encoder for tests: builds PNG files in every color type / bit depth / interlace mode with
/// selectable scanline filters, tRNS chunks and zlib compression levels. Independent of the decoder under test
/// (uses the BCL <see cref="ZLibStream"/> for compression).
/// </summary>
internal sealed class PngTestImage
{
    public required int Width { get; init; }
    public required int Height { get; init; }
    public required int ColorType { get; init; }
    public required int BitDepth { get; init; }
    public bool Interlace { get; init; }
    public byte[]? Palette { get; init; }
    public byte[]? Trns { get; init; }

    /// <summary>Returns the raw samples of one pixel in native channel order (palette: the palette index).</summary>
    public required Func<int, int, ushort[]> Samples { get; init; }

    /// <summary>Filter type for scanline <paramref name="row"/> (0..4), or -1 for "cycle 0,1,2,3,4".</summary>
    public int Filter { get; init; } = -1;

    public CompressionLevel Compression { get; init; } = CompressionLevel.Optimal;

    /// <summary>Corrupts the CRC of the first IDAT chunk when true.</summary>
    public bool CorruptIdatCrc { get; init; }

    /// <summary>Appends trailing garbage after IEND when true.</summary>
    public bool TrailingGarbage { get; init; }
}

internal static class PngTestEncoder
{
    private static readonly uint[] CrcTable = BuildCrcTable();
    private static readonly int[] PassXStart = [0, 4, 0, 2, 0, 1, 0];
    private static readonly int[] PassYStart = [0, 0, 4, 0, 2, 0, 1];
    private static readonly int[] PassXStep = [8, 8, 4, 4, 2, 2, 1];
    private static readonly int[] PassYStep = [8, 8, 8, 4, 4, 2, 2];

    public static byte[] Encode(PngTestImage image)
    {
        byte[] raw = BuildFilteredScanlines(image);
        byte[] compressed;
        using (var ms = new MemoryStream())
        {
            using (var z = new ZLibStream(ms, image.Compression, leaveOpen: true))
            {
                z.Write(raw);
            }

            compressed = ms.ToArray();
        }

        using var output = new MemoryStream();
        output.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);

        byte[] ihdr = new byte[13];
        BinaryPrimitives.WriteUInt32BigEndian(ihdr.AsSpan(0, 4), (uint)image.Width);
        BinaryPrimitives.WriteUInt32BigEndian(ihdr.AsSpan(4, 4), (uint)image.Height);
        ihdr[8] = (byte)image.BitDepth;
        ihdr[9] = (byte)image.ColorType;
        ihdr[10] = 0;
        ihdr[11] = 0;
        ihdr[12] = (byte)(image.Interlace ? 1 : 0);
        WriteChunk(output, "IHDR", ihdr);

        if (image.Palette is not null)
        {
            WriteChunk(output, "PLTE", image.Palette);
        }

        if (image.Trns is not null)
        {
            WriteChunk(output, "tRNS", image.Trns);
        }

        // Split IDAT into two chunks to exercise chunk reassembly.
        int split = image.CorruptIdatCrc ? compressed.Length : compressed.Length / 2;
        WriteChunk(output, "IDAT", compressed.AsSpan(0, split).ToArray(), corruptCrc: image.CorruptIdatCrc);
        if (split < compressed.Length)
        {
            WriteChunk(output, "IDAT", compressed.AsSpan(split).ToArray());
        }

        WriteChunk(output, "IEND", []);
        if (image.TrailingGarbage)
        {
            output.Write([0xDE, 0xAD, 0xBE, 0xEF]);
        }

        return output.ToArray();
    }

    /// <summary>Compresses <paramref name="data"/> as a zlib stream (for custom/raw PNG chunk tests).</summary>
    public static byte[] Zlib(byte[] data, CompressionLevel level = CompressionLevel.Optimal)
    {
        using var ms = new MemoryStream();
        using (var z = new ZLibStream(ms, level, leaveOpen: true))
        {
            z.Write(data);
        }

        return ms.ToArray();
    }

    /// <summary>Builds a PNG from explicit header fields and raw zlib data (for malformed/edge-case tests).</summary>
    public static byte[] BuildCustom(int width, int height, byte bitDepth, byte colorType, byte interlace, byte[]? palette, byte[]? trns, byte[] zlibData, byte compression = 0, byte filter = 0)
    {
        using var output = new MemoryStream();
        output.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
        byte[] ihdr = new byte[13];
        BinaryPrimitives.WriteUInt32BigEndian(ihdr.AsSpan(0, 4), (uint)width);
        BinaryPrimitives.WriteUInt32BigEndian(ihdr.AsSpan(4, 4), (uint)height);
        ihdr[8] = bitDepth;
        ihdr[9] = colorType;
        ihdr[10] = compression;
        ihdr[11] = filter;
        ihdr[12] = interlace;
        WriteChunk(output, "IHDR", ihdr);
        if (palette is not null)
        {
            WriteChunk(output, "PLTE", palette);
        }

        if (trns is not null)
        {
            WriteChunk(output, "tRNS", trns);
        }

        WriteChunk(output, "IDAT", zlibData);
        WriteChunk(output, "IEND", []);
        return output.ToArray();
    }

    /// <summary>Inserts a chunk (with a valid CRC) directly after the IHDR chunk of an encoded PNG.</summary>
    public static byte[] InsertChunkAfterIhdr(byte[] png, string type, byte[] data)
    {
        const int insertAt = 8 + 12 + 13; // signature + IHDR chunk
        using var output = new MemoryStream();
        output.Write(png, 0, insertAt);
        WriteChunk(output, type, data);
        output.Write(png, insertAt, png.Length - insertAt);
        return output.ToArray();
    }

    private static int Channels(int colorType) => colorType switch
    {
        0 => 1,
        2 => 3,
        3 => 1,
        4 => 2,
        6 => 4,
        _ => throw new ArgumentOutOfRangeException(nameof(colorType)),
    };

    private static byte[] BuildFilteredScanlines(PngTestImage image)
    {
        int channels = Channels(image.ColorType);
        int bitsPerPixel = channels * image.BitDepth;
        int rowBytes = (int)(((long)image.Width * bitsPerPixel + 7) >> 3);
        int bpp = Math.Max(1, bitsPerPixel >> 3);
        using var raw = new MemoryStream();

        if (!image.Interlace)
        {
            byte[] prev = new byte[rowBytes];
            byte[] current = new byte[rowBytes];
            for (int y = 0; y < image.Height; y++)
            {
                FillRow(image, channels, y, 0, 0, 1, image.Width, current, rowBytes);
                int filter = image.Filter >= 0 ? image.Filter : y % 5;
                WriteFilteredRow(raw, current, y == 0 ? null : prev, filter, bpp);
                (prev, current) = (current, prev);
            }

            return raw.ToArray();
        }

        for (int pass = 0; pass < 7; pass++)
        {
            int pw = image.Width <= PassXStart[pass] ? 0 : (image.Width - PassXStart[pass] + PassXStep[pass] - 1) / PassXStep[pass];
            int ph = image.Height <= PassYStart[pass] ? 0 : (image.Height - PassYStart[pass] + PassYStep[pass] - 1) / PassYStep[pass];
            if (pw == 0 || ph == 0)
            {
                continue;
            }

            int passRowBytes = (int)(((long)pw * bitsPerPixel + 7) >> 3);
            byte[] prev = new byte[passRowBytes];
            byte[] current = new byte[passRowBytes];
            for (int y = 0; y < ph; y++)
            {
                FillRow(image, channels, PassYStart[pass] + (y * PassYStep[pass]), PassXStart[pass], y, PassXStep[pass], pw, current, passRowBytes);
                int filter = image.Filter >= 0 ? image.Filter : (y + pass) % 5;
                WriteFilteredRow(raw, current, y == 0 ? null : prev, filter, bpp);
                (prev, current) = (current, prev);
            }
        }

        return raw.ToArray();
    }

    private static void FillRow(PngTestImage image, int channels, int y, int xStart, int rowIndex, int xStep, int count, byte[] row, int rowBytes)
    {
        Array.Clear(row, 0, Math.Min(rowBytes, row.Length));
        int bitPos = 0;
        for (int i = 0; i < count; i++)
        {
            int x = xStart + (i * xStep);
            ushort[] samples = image.Samples(x, y);
            if (samples.Length != channels)
            {
                throw new InvalidOperationException($"Pixel ({x},{y}) returned {samples.Length} samples, expected {channels}.");
            }

            if (image.BitDepth == 8)
            {
                for (int c = 0; c < channels; c++)
                {
                    row[bitPos >> 3] = (byte)samples[c];
                    bitPos += 8;
                }
            }
            else if (image.BitDepth == 16)
            {
                for (int c = 0; c < channels; c++)
                {
                    row[bitPos >> 3] = (byte)(samples[c] >> 8);
                    row[(bitPos >> 3) + 1] = (byte)samples[c];
                    bitPos += 16;
                }
            }
            else
            {
                int value = samples[0];
                int max = (1 << image.BitDepth) - 1;
                if (value > max)
                {
                    throw new InvalidOperationException($"Sample {value} does not fit {image.BitDepth} bits.");
                }

                int shift = 8 - image.BitDepth - (bitPos & 7);
                row[bitPos >> 3] |= (byte)(value << shift);
                bitPos += image.BitDepth;
            }
        }
    }

    private static void WriteFilteredRow(MemoryStream raw, byte[] current, byte[]? prev, int filter, int bpp)
    {
        raw.WriteByte((byte)filter);
        int n = current.Length;
        byte[] filtered = new byte[n];
        for (int i = 0; i < n; i++)
        {
            int a = i >= bpp ? current[i - bpp] : 0;
            int b = prev is null ? 0 : prev[i];
            int c = prev is not null && i >= bpp ? prev[i - bpp] : 0;
            int predictor = filter switch
            {
                0 => 0,
                1 => a,
                2 => b,
                3 => (a + b) >> 1,
                4 => Paeth(a, b, c),
                _ => throw new ArgumentOutOfRangeException(nameof(filter)),
            };
            filtered[i] = (byte)(current[i] - predictor);
        }

        raw.Write(filtered);
    }

    private static int Paeth(int a, int b, int c)
    {
        int p = a + b - c;
        int pa = Math.Abs(p - a);
        int pb = Math.Abs(p - b);
        int pc = Math.Abs(p - c);
        if (pa <= pb && pa <= pc)
        {
            return a;
        }

        return pb <= pc ? b : c;
    }

    private static void WriteChunk(Stream output, string type, byte[] data, bool corruptCrc = false)
    {
        Span<byte> header = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(header, (uint)data.Length);
        output.Write(header);
        byte[] typeBytes = [(byte)type[0], (byte)type[1], (byte)type[2], (byte)type[3]];
        output.Write(typeBytes);
        output.Write(data);
        byte[] crcInput = new byte[4 + data.Length];
        typeBytes.CopyTo(crcInput, 0);
        data.CopyTo(crcInput, 4);
        uint crc = Crc32(crcInput);
        if (corruptCrc)
        {
            crc ^= 0xFFFFFFFFu;
        }

        Span<byte> crcBytes = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(crcBytes, crc);
        output.Write(crcBytes);
    }

    private static uint[] BuildCrcTable()
    {
        var table = new uint[256];
        for (uint n = 0; n < 256; n++)
        {
            uint c = n;
            for (int k = 0; k < 8; k++)
            {
                c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
            }

            table[n] = c;
        }

        return table;
    }

    private static uint Crc32(ReadOnlySpan<byte> data)
    {
        uint crc = 0xFFFFFFFFu;
        for (int i = 0; i < data.Length; i++)
        {
            crc = CrcTable[(crc ^ data[i]) & 0xFF] ^ (crc >> 8);
        }

        return crc ^ 0xFFFFFFFFu;
    }
}
