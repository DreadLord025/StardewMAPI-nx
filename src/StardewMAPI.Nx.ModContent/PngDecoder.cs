using System.Buffers.Binary;
using System.Text;

namespace StardewMAPI.Nx.ModContent;

/// <summary>
/// Managed PNG decoder producing straight RGBA8 rows. Supports color types 0 (gray, 1/2/4/8/16-bit),
/// 2 (RGB, 8/16-bit), 3 (palette, 1/2/4/8-bit), 4 (gray+alpha, 8/16-bit) and 6 (RGBA, 8/16-bit),
/// <c>tRNS</c> transparency for gray/RGB/palette, all five scanline filters and Adam7 interlacing.
/// </summary>
internal static class PngDecoder
{
    // Switch/host safety budget: 16M pixels caps one Color[]/RGBA buffer at 64 MiB.
    public const int MaxPixels = 16 * 1024 * 1024;
    // Decoded working set (RGBA output + inflated scanlines) accepted by the managed decoder.
    internal const long MaxWorkingBytes = 96L * 1024 * 1024;
    // Compressed input/IDAT budget: one accepted working set worth of bytes at most.
    internal const int MaxInputBytes = (int)MaxWorkingBytes;
    private const int MaxDimension = 65535;

    private static readonly byte[] Signature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
    private static readonly uint[] CrcTable = BuildCrcTable();

    // Adam7 interlace passes.
    private static readonly int[] PassXStart = [0, 4, 0, 2, 0, 1, 0];
    private static readonly int[] PassYStart = [0, 0, 4, 0, 2, 0, 1];
    private static readonly int[] PassXStep = [8, 8, 4, 4, 2, 2, 1];
    private static readonly int[] PassYStep = [8, 8, 8, 4, 4, 2, 2];

    private sealed class PngHeader
    {
        public int Width;
        public int Height;
        public int BitDepth;
        public int ColorType;
        public int Interlace;
        public byte[]? Palette;
        public int PaletteCount;
        public byte[]? Trns;
    }

    /// <summary>Decodes a PNG file into straight RGBA8 bytes (4 bytes per pixel, row-major, top-to-bottom).</summary>
    public static byte[] DecodeRgba(ReadOnlySpan<byte> png, out int width, out int height)
    {
        if (png.Length > MaxInputBytes)
        {
            throw new InvalidDataException($"PNG: input {png.Length} bytes exceeds the supported {MaxInputBytes} byte input limit.");
        }

        PngHeader header = Parse(png, out List<IdatSlice> idatSlices);
        width = header.Width;
        height = header.Height;

        ReadOnlySpan<byte> idat;
        if (idatSlices.Count == 1)
        {
            idat = png.Slice(idatSlices[0].Offset, idatSlices[0].Length);
        }
        else if (idatSlices.Count == 0)
        {
            idat = ReadOnlySpan<byte>.Empty;
        }
        else
        {
            int total = 0;
            for (int i = 0; i < idatSlices.Count; i++)
            {
                total = checked(total + idatSlices[i].Length);
            }

            byte[] combined = new byte[total];
            int offset = 0;
            for (int i = 0; i < idatSlices.Count; i++)
            {
                IdatSlice slice = idatSlices[i];
                png.Slice(slice.Offset, slice.Length).CopyTo(combined.AsSpan(offset, slice.Length));
                offset += slice.Length;
            }

            idat = combined;
        }

        int bitsPerPixel = BitsPerPixel(header.ColorType, header.BitDepth);
        int filterBpp = Math.Max(1, bitsPerPixel >> 3);
        byte[] rgba = new byte[checked(width * height * 4)];

        if (header.Interlace == 0)
        {
            int rowBytes = checked((int)(((long)width * bitsPerPixel + 7) >> 3));
            long expected = (long)height * (1 + rowBytes);
            if (expected > int.MaxValue)
            {
                throw new InvalidDataException("PNG: decompressed image data is too large.");
            }

            byte[] raw = Inflater.InflateZlib(idat, (int)expected);
            for (int y = 0; y < height; y++)
            {
                int rowStart = y * (1 + rowBytes);
                int filter = raw[rowStart];
                if (filter > 4)
                {
                    throw new InvalidDataException($"PNG: unknown scanline filter type {filter} on row {y}.");
                }

                Span<byte> row = raw.AsSpan(rowStart + 1, rowBytes);
                ReadOnlySpan<byte> prev = y == 0 ? ReadOnlySpan<byte>.Empty : raw.AsSpan(rowStart - rowBytes, rowBytes);
                Unfilter(row, prev, filter, filterBpp);
                ConvertRow(row, width, header, rgba.AsSpan(y * width * 4, width * 4));
            }
        }
        else
        {
            DecodeInterlaced(header, idat, rgba, bitsPerPixel, filterBpp);
        }

        return rgba;
    }

    private readonly struct IdatSlice
    {
        public IdatSlice(int offset, int length)
        {
            Offset = offset;
            Length = length;
        }

        public int Offset { get; }
        public int Length { get; }
    }

    private static void DecodeInterlaced(PngHeader header, ReadOnlySpan<byte> idat, byte[] rgba, int bitsPerPixel, int filterBpp)
    {
        int width = header.Width;
        int height = header.Height;
        Span<int> passWidth = stackalloc int[7];
        Span<int> passHeight = stackalloc int[7];
        Span<int> passRowBytes = stackalloc int[7];
        long total = 0;
        for (int pass = 0; pass < 7; pass++)
        {
            int pw = width <= PassXStart[pass] ? 0 : (width - PassXStart[pass] + PassXStep[pass] - 1) / PassXStep[pass];
            int ph = height <= PassYStart[pass] ? 0 : (height - PassYStart[pass] + PassYStep[pass] - 1) / PassYStep[pass];
            passWidth[pass] = pw;
            passHeight[pass] = ph;
            if (pw == 0 || ph == 0)
            {
                passRowBytes[pass] = 0;
                continue;
            }

            passRowBytes[pass] = checked((int)(((long)pw * bitsPerPixel + 7) >> 3));
            total += (long)ph * (1 + passRowBytes[pass]);
        }

        if (total > int.MaxValue)
        {
            throw new InvalidDataException("PNG: decompressed image data is too large.");
        }

        byte[] raw = Inflater.InflateZlib(idat, (int)total);
        int maxRowBytes = checked((int)(((long)width * bitsPerPixel + 7) >> 3));
        byte[] row = new byte[maxRowBytes];
        byte[] prev = new byte[maxRowBytes];
        int pos = 0;
        for (int pass = 0; pass < 7; pass++)
        {
            int pw = passWidth[pass];
            int ph = passHeight[pass];
            if (pw == 0 || ph == 0)
            {
                continue;
            }

            int rowBytes = passRowBytes[pass];
            byte[] passRgba = new byte[pw * 4];
            int xStart = PassXStart[pass];
            int yStart = PassYStart[pass];
            int xStep = PassXStep[pass];
            int yStep = PassYStep[pass];
            for (int y = 0; y < ph; y++)
            {
                int filter = raw[pos++];
                if (filter > 4)
                {
                    throw new InvalidDataException($"PNG: unknown scanline filter type {filter} in interlace pass {pass}.");
                }

                raw.AsSpan(pos, rowBytes).CopyTo(row);
                pos += rowBytes;
                ReadOnlySpan<byte> prevRow = y == 0 ? ReadOnlySpan<byte>.Empty : prev.AsSpan(0, rowBytes);
                Unfilter(row.AsSpan(0, rowBytes), prevRow, filter, filterBpp);
                ConvertRow(row.AsSpan(0, rowBytes), pw, header, passRgba);

                int destY = yStart + (y * yStep);
                for (int x = 0; x < pw; x++)
                {
                    int destX = xStart + (x * xStep);
                    int dst = ((destY * width) + destX) * 4;
                    int src = x * 4;
                    rgba[dst] = passRgba[src];
                    rgba[dst + 1] = passRgba[src + 1];
                    rgba[dst + 2] = passRgba[src + 2];
                    rgba[dst + 3] = passRgba[src + 3];
                }

                (prev, row) = (row, prev);
            }
        }
    }

    private static PngHeader Parse(ReadOnlySpan<byte> png, out List<IdatSlice> idatSlices)
    {
        if (png.Length < 8 || !png[..8].SequenceEqual(Signature))
        {
            throw new InvalidDataException("PNG: invalid file signature (not a PNG image).");
        }

        var header = new PngHeader();
        bool seenIhdr = false;
        bool seenIend = false;
        bool seenPlte = false;
        bool seenIdat = false;
        long maxIdatBytes = 0;
        long totalIdatBytes = 0;
        var slices = new List<IdatSlice>();
        int pos = 8;

        while (pos < png.Length)
        {
            if (pos + 12 > png.Length)
            {
                throw new InvalidDataException("PNG: truncated chunk header.");
            }

            uint lengthU = BinaryPrimitives.ReadUInt32BigEndian(png.Slice(pos, 4));
            if (lengthU > int.MaxValue)
            {
                throw new InvalidDataException("PNG: invalid chunk length.");
            }

            int length = (int)lengthU;
            if ((long)pos + 12 + length > png.Length)
            {
                throw new InvalidDataException("PNG: truncated chunk data.");
            }

            ReadOnlySpan<byte> typeBytes = png.Slice(pos + 4, 4);
            int chunkDataOffset = pos + 8;
            ReadOnlySpan<byte> data = png.Slice(chunkDataOffset, length);
            uint expectedCrc = BinaryPrimitives.ReadUInt32BigEndian(png.Slice(pos + 8 + length, 4));
            uint actualCrc = Crc32(png.Slice(pos + 4, 4 + length));
            string type = Encoding.ASCII.GetString(typeBytes);
            if (actualCrc != expectedCrc)
            {
                throw new InvalidDataException($"PNG: CRC mismatch in '{type}' chunk.");
            }

            if (!seenIhdr && type != "IHDR")
            {
                throw new InvalidDataException("PNG: first chunk is not IHDR.");
            }

            pos += 12 + length;
            switch (type)
            {
                case "IHDR":
                    if (seenIhdr)
                    {
                        throw new InvalidDataException("PNG: duplicate IHDR chunk.");
                    }

                    if (length != 13)
                    {
                        throw new InvalidDataException("PNG: IHDR chunk must be 13 bytes.");
                    }

                    uint w = BinaryPrimitives.ReadUInt32BigEndian(data[..4]);
                    uint h = BinaryPrimitives.ReadUInt32BigEndian(data.Slice(4, 4));
                    if (w == 0 || h == 0 || w > MaxDimension || h > MaxDimension)
                    {
                        throw new InvalidDataException($"PNG: invalid or unsupported image dimensions {w}x{h} (limit {MaxDimension}x{MaxDimension}).");
                    }

                    if ((long)w * h > MaxPixels)
                    {
                        throw new InvalidDataException($"PNG: image {w}x{h} exceeds the supported {MaxPixels} pixel limit.");
                    }

                    header.Width = (int)w;
                    header.Height = (int)h;
                    header.BitDepth = data[8];
                    header.ColorType = data[9];
                    int compression = data[10];
                    int filter = data[11];
                    int interlace = data[12];
                    if (compression != 0)
                    {
                        throw new InvalidDataException($"PNG: unsupported compression method {compression}.");
                    }

                    if (filter != 0)
                    {
                        throw new InvalidDataException($"PNG: unsupported filter method {filter}.");
                    }

                    if (interlace is not (0 or 1))
                    {
                        throw new InvalidDataException($"PNG: unsupported interlace method {interlace}.");
                    }

                    ValidateColorType(header.ColorType, header.BitDepth);
                    int headerBitsPerPixel = BitsPerPixel(header.ColorType, header.BitDepth);
                    ValidateWorkingSet((int)w, (int)h, headerBitsPerPixel);

                    // Bound compressed IDAT data near the expected inflated scanline size (+64 KiB
                    // minimum slack, 6.25% for larger images) so a tiny 1x1 PNG cannot carry a huge IDAT.
                    long expectedRaw = ComputeRawBytes((int)w, (int)h, headerBitsPerPixel, interlace != 0);
                    long idatLimit = expectedRaw + Math.Max(64L * 1024, expectedRaw / 16);
                    maxIdatBytes = Math.Min(MaxInputBytes, idatLimit);
                    header.Interlace = interlace;
                    seenIhdr = true;
                    break;

                case "PLTE":
                    if (seenIdat)
                    {
                        throw new InvalidDataException("PNG: PLTE chunk after IDAT.");
                    }

                    if (header.ColorType == 3)
                    {
                        if (length == 0 || (length % 3) != 0 || length / 3 > 256)
                        {
                            throw new InvalidDataException("PNG: invalid PLTE chunk length.");
                        }

                        if (header.Trns is not null)
                        {
                            throw new InvalidDataException("PNG: PLTE chunk after tRNS.");
                        }

                        header.Palette = data.ToArray();
                        header.PaletteCount = length / 3;
                        seenPlte = true;
                    }

                    break;

                case "tRNS":
                    if (seenIdat)
                    {
                        throw new InvalidDataException("PNG: tRNS chunk after IDAT.");
                    }

                    switch (header.ColorType)
                    {
                        case 0:
                            if (length != 2)
                            {
                                throw new InvalidDataException("PNG: tRNS chunk for grayscale must be 2 bytes.");
                            }

                            header.Trns = data.ToArray();
                            break;
                        case 2:
                            if (length != 6)
                            {
                                throw new InvalidDataException("PNG: tRNS chunk for RGB must be 6 bytes.");
                            }

                            header.Trns = data.ToArray();
                            break;
                        case 3:
                            if (!seenPlte)
                            {
                                throw new InvalidDataException("PNG: tRNS chunk before PLTE.");
                            }

                            if (length == 0 || length > header.PaletteCount)
                            {
                                throw new InvalidDataException("PNG: invalid tRNS chunk length for palette image.");
                            }

                            header.Trns = data.ToArray();
                            break;
                        default:
                            // tRNS is not allowed for grayscale+alpha / RGBA; ignore like libpng warns.
                            break;
                    }

                    break;

                case "IDAT":
                    if (header.ColorType == 3 && !seenPlte)
                    {
                        throw new InvalidDataException("PNG: palette image has no PLTE chunk before IDAT.");
                    }

                    if ((long)totalIdatBytes + length > maxIdatBytes)
                    {
                        throw new InvalidDataException($"PNG: compressed image data ({((long)totalIdatBytes + length)} bytes) exceeds the supported {maxIdatBytes} byte limit for a {header.Width}x{header.Height} image.");
                    }

                    totalIdatBytes += length;
                    if (length > 0)
                    {
                        slices.Add(new IdatSlice(chunkDataOffset, length));
                    }

                    seenIdat = true;
                    break;

                case "IEND":
                    if (length != 0)
                    {
                        throw new InvalidDataException("PNG: IEND chunk must be empty.");
                    }

                    seenIend = true;
                    break;

                default:
                    if ((typeBytes[0] & 0x20) == 0)
                    {
                        throw new InvalidDataException($"PNG: unsupported critical chunk '{type}'.");
                    }

                    break;
            }

            if (seenIend)
            {
                break;
            }
        }

        if (!seenIhdr)
        {
            throw new InvalidDataException("PNG: missing IHDR chunk.");
        }

        if (!seenIdat)
        {
            throw new InvalidDataException("PNG: missing IDAT chunk.");
        }

        if (!seenIend)
        {
            throw new InvalidDataException("PNG: missing IEND chunk (truncated file).");
        }

        idatSlices = slices;
        return header;
    }

    private static long ComputeRawBytes(int width, int height, int bitsPerPixel, bool interlaced)
    {
        if (!interlaced)
        {
            long rowBytes = ((long)width * bitsPerPixel + 7) >> 3;
            return (long)height * (1 + rowBytes);
        }

        long total = 0;
        for (int pass = 0; pass < 7; pass++)
        {
            int pw = width <= PassXStart[pass] ? 0 : (width - PassXStart[pass] + PassXStep[pass] - 1) / PassXStep[pass];
            int ph = height <= PassYStart[pass] ? 0 : (height - PassYStart[pass] + PassYStep[pass] - 1) / PassYStep[pass];
            if (pw == 0 || ph == 0)
            {
                continue;
            }

            long rowBytes = ((long)pw * bitsPerPixel + 7) >> 3;
            total += (long)ph * (1 + rowBytes);
        }

        return total;
    }

    private static void ValidateColorType(int colorType, int bitDepth)
    {
        bool valid = colorType switch
        {
            0 => bitDepth is 1 or 2 or 4 or 8 or 16,
            2 or 4 or 6 => bitDepth is 8 or 16,
            3 => bitDepth is 1 or 2 or 4 or 8,
            _ => false,
        };
        if (!valid)
        {
            throw new InvalidDataException($"PNG: unsupported color type {colorType} with bit depth {bitDepth}.");
        }
    }

    private static void ValidateWorkingSet(int width, int height, int bitsPerPixel)
    {
        long pixels = (long)width * height;
        long rowBytes = ((long)width * bitsPerPixel + 7) >> 3;
        long workingBytes = (pixels * 4) + ((long)height * (1 + rowBytes));
        if (workingBytes > MaxWorkingBytes)
        {
            throw new InvalidDataException($"PNG: image {width}x{height} needs {workingBytes} bytes of working memory, exceeding the supported {MaxWorkingBytes} byte working-set limit.");
        }
    }

    /// <summary>Validates the output dimensions for decoders that allocate a <see cref="Color"/> array (native PNG/WebP).</summary>
    internal static void ValidateOutputDimensions(int width, int height)
    {
        if (width <= 0 || height <= 0 || (long)width * height > MaxPixels)
        {
            throw new InvalidDataException($"Image {width}x{height} exceeds the supported {MaxPixels} pixel limit.");
        }

        long bytes = (long)width * height * 4;
        if (bytes > MaxWorkingBytes)
        {
            throw new InvalidDataException($"Image {width}x{height} needs {bytes} bytes of pixel memory, exceeding the supported {MaxWorkingBytes} byte limit.");
        }
    }

    private static int BitsPerPixel(int colorType, int bitDepth) => colorType switch
    {
        0 => bitDepth,
        2 => bitDepth * 3,
        3 => bitDepth,
        4 => bitDepth * 2,
        6 => bitDepth * 4,
        _ => throw new InvalidDataException($"PNG: unsupported color type {colorType}."),
    };

    private static void Unfilter(Span<byte> cur, ReadOnlySpan<byte> prev, int filter, int bpp)
    {
        int n = cur.Length;
        switch (filter)
        {
            case 0:
                return;

            case 1:
                for (int i = bpp; i < n; i++)
                {
                    cur[i] = (byte)(cur[i] + cur[i - bpp]);
                }

                return;

            case 2:
                if (prev.IsEmpty)
                {
                    return;
                }

                for (int i = 0; i < n; i++)
                {
                    cur[i] = (byte)(cur[i] + prev[i]);
                }

                return;

            case 3:
                for (int i = 0; i < n; i++)
                {
                    int a = i >= bpp ? cur[i - bpp] : 0;
                    int b = prev.IsEmpty ? 0 : prev[i];
                    cur[i] = (byte)(cur[i] + ((a + b) >> 1));
                }

                return;

            case 4:
                for (int i = 0; i < n; i++)
                {
                    int a = i >= bpp ? cur[i - bpp] : 0;
                    int b = prev.IsEmpty ? 0 : prev[i];
                    int c = i >= bpp && !prev.IsEmpty ? prev[i - bpp] : 0;
                    cur[i] = (byte)(cur[i] + Paeth(a, b, c));
                }

                return;
        }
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

    private static void ConvertRow(ReadOnlySpan<byte> row, int pixelCount, PngHeader h, Span<byte> dst)
    {
        int depth = h.BitDepth;
        switch (h.ColorType)
        {
            case 6: // RGBA
                if (depth == 8)
                {
                    row[..(pixelCount * 4)].CopyTo(dst);
                    return;
                }

                for (int x = 0, s = 0; x < pixelCount; x++, s += 8)
                {
                    int o = x * 4;
                    dst[o] = To8Bit((row[s] << 8) | row[s + 1]);
                    dst[o + 1] = To8Bit((row[s + 2] << 8) | row[s + 3]);
                    dst[o + 2] = To8Bit((row[s + 4] << 8) | row[s + 5]);
                    dst[o + 3] = To8Bit((row[s + 6] << 8) | row[s + 7]);
                }

                return;

            case 2: // RGB
                if (depth == 8)
                {
                    byte[]? trns = h.Trns;
                    bool hasTrns = trns is not null;
                    for (int x = 0, s = 0; x < pixelCount; x++, s += 3)
                    {
                        byte r = row[s];
                        byte g = row[s + 1];
                        byte b = row[s + 2];
                        byte a = hasTrns && trns![0] == 0 && trns[2] == 0 && trns[4] == 0 && trns[1] == r && trns[3] == g && trns[5] == b ? (byte)0 : (byte)255;
                        int o = x * 4;
                        dst[o] = r;
                        dst[o + 1] = g;
                        dst[o + 2] = b;
                        dst[o + 3] = a;
                    }

                    return;
                }

                for (int x = 0, s = 0; x < pixelCount; x++, s += 6)
                {
                    int r16 = (row[s] << 8) | row[s + 1];
                    int g16 = (row[s + 2] << 8) | row[s + 3];
                    int b16 = (row[s + 4] << 8) | row[s + 5];
                    byte a = (byte)255;
                    if (h.Trns is not null && r16 == ReadU16(h.Trns, 0) && g16 == ReadU16(h.Trns, 2) && b16 == ReadU16(h.Trns, 4))
                    {
                        a = 0;
                    }

                    int o = x * 4;
                    dst[o] = To8Bit(r16);
                    dst[o + 1] = To8Bit(g16);
                    dst[o + 2] = To8Bit(b16);
                    dst[o + 3] = a;
                }

                return;

            case 0: // grayscale
                if (depth is 1 or 2 or 4)
                {
                    int trnsValue = h.Trns is null ? -1 : ReadU16(h.Trns, 0);
                    for (int x = 0; x < pixelCount; x++)
                    {
                        int raw = ReadPacked(row, x, depth);
                        byte gray = depth switch
                        {
                            1 => raw != 0 ? (byte)255 : (byte)0,
                            2 => (byte)(raw * 85),
                            _ => (byte)(raw * 17),
                        };
                        byte a = raw == trnsValue ? (byte)0 : (byte)255;
                        int o = x * 4;
                        dst[o] = gray;
                        dst[o + 1] = gray;
                        dst[o + 2] = gray;
                        dst[o + 3] = a;
                    }

                    return;
                }

                if (depth == 8)
                {
                    int trnsValue = h.Trns is null ? -1 : ReadU16(h.Trns, 0);
                    for (int x = 0; x < pixelCount; x++)
                    {
                        byte gray = row[x];
                        byte a = gray == trnsValue ? (byte)0 : (byte)255;
                        int o = x * 4;
                        dst[o] = gray;
                        dst[o + 1] = gray;
                        dst[o + 2] = gray;
                        dst[o + 3] = a;
                    }

                    return;
                }

                {
                    int trnsValue = h.Trns is null ? -1 : ReadU16(h.Trns, 0);
                    for (int x = 0, s = 0; x < pixelCount; x++, s += 2)
                    {
                        int raw = (row[s] << 8) | row[s + 1];
                        byte gray = To8Bit(raw);
                        byte a = raw == trnsValue ? (byte)0 : (byte)255;
                        int o = x * 4;
                        dst[o] = gray;
                        dst[o + 1] = gray;
                        dst[o + 2] = gray;
                        dst[o + 3] = a;
                    }

                    return;
                }

            case 4: // grayscale + alpha
                if (depth == 8)
                {
                    for (int x = 0, s = 0; x < pixelCount; x++, s += 2)
                    {
                        byte gray = row[s];
                        int o = x * 4;
                        dst[o] = gray;
                        dst[o + 1] = gray;
                        dst[o + 2] = gray;
                        dst[o + 3] = row[s + 1];
                    }

                    return;
                }

                for (int x = 0, s = 0; x < pixelCount; x++, s += 4)
                {
                    byte gray = To8Bit((row[s] << 8) | row[s + 1]);
                    byte alpha = To8Bit((row[s + 2] << 8) | row[s + 3]);
                    int o = x * 4;
                    dst[o] = gray;
                    dst[o + 1] = gray;
                    dst[o + 2] = gray;
                    dst[o + 3] = alpha;
                }

                return;

            case 3: // palette
                {
                    byte[] palette = h.Palette!;
                    byte[]? trns = h.Trns;
                    int paletteCount = h.PaletteCount;
                    for (int x = 0; x < pixelCount; x++)
                    {
                        int index = depth == 8 ? row[x] : ReadPacked(row, x, depth);
                        if (index >= paletteCount)
                        {
                            throw new InvalidDataException($"PNG: palette index {index} is out of range (palette has {paletteCount} entries).");
                        }

                        int p = index * 3;
                        int o = x * 4;
                        dst[o] = palette[p];
                        dst[o + 1] = palette[p + 1];
                        dst[o + 2] = palette[p + 2];
                        dst[o + 3] = trns is not null && index < trns.Length ? trns[index] : (byte)255;
                    }

                    return;
                }
        }
    }

    private static int ReadPacked(ReadOnlySpan<byte> row, int sampleIndex, int depth)
    {
        int bitPos = sampleIndex * depth;
        int shift = 8 - depth - (bitPos & 7);
        return (row[bitPos >> 3] >> shift) & ((1 << depth) - 1);
    }

    private static int ReadU16(byte[] data, int offset) => (data[offset] << 8) | data[offset + 1];

    // PNG 16-bit samples are reduced to 8 bits by libpng's strip-16 transform (high byte).
    private static byte To8Bit(int value16) => (byte)(value16 >> 8);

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

/// <summary>Minimal zlib/DEFLATE (RFC 1950/1951) inflater for PNG <c>IDAT</c> data.</summary>
internal static class Inflater
{
    private static readonly int[] LengthBase = [3, 4, 5, 6, 7, 8, 9, 10, 11, 13, 15, 17, 19, 23, 27, 31, 35, 43, 51, 59, 67, 83, 99, 115, 131, 163, 195, 227, 258];
    private static readonly int[] LengthExtra = [0, 0, 0, 0, 0, 0, 0, 0, 1, 1, 1, 1, 2, 2, 2, 2, 3, 3, 3, 3, 4, 4, 4, 4, 5, 5, 5, 5, 0];
    private static readonly int[] DistanceBase = [1, 2, 3, 4, 5, 7, 9, 13, 17, 25, 33, 49, 65, 97, 129, 193, 257, 385, 513, 769, 1025, 1537, 2049, 3073, 4097, 6145, 8193, 12289, 16385, 24577];
    private static readonly int[] DistanceExtra = [0, 0, 0, 0, 1, 1, 2, 2, 3, 3, 4, 4, 5, 5, 6, 6, 7, 7, 8, 8, 9, 9, 10, 10, 11, 11, 12, 12, 13, 13];
    private static readonly int[] CodeLengthOrder = [16, 17, 18, 0, 8, 7, 9, 6, 10, 5, 11, 4, 12, 3, 13, 2, 14, 1, 15];

    private static readonly Huffman FixedLiteralTree = CreateFixedLiteralTree();
    private static readonly Huffman FixedDistanceTree = CreateFixedTree(32, 5);

    public static byte[] InflateZlib(ReadOnlySpan<byte> zdata, int expectedLength)
    {
        if (zdata.Length < 6)
        {
            throw new InvalidDataException("PNG: compressed image data is missing or too short.");
        }

        byte cmf = zdata[0];
        byte flg = zdata[1];
        if ((cmf & 0x0F) != 8)
        {
            throw new InvalidDataException($"PNG: unsupported zlib compression method {cmf & 0x0F}.");
        }

        if ((cmf >> 4) > 7)
        {
            throw new InvalidDataException("PNG: invalid zlib window size.");
        }

        if (((((cmf << 8) | flg)) % 31) != 0)
        {
            throw new InvalidDataException("PNG: invalid zlib header check bits.");
        }

        if ((flg & 0x20) != 0)
        {
            throw new InvalidDataException("PNG: zlib preset dictionary is not supported.");
        }

        var reader = new BitReader(zdata, 2);
        byte[] output = new byte[expectedLength];
        int outPos = 0;
        bool final;
        do
        {
            final = reader.ReadBits(1) != 0;
            int blockType = reader.ReadBits(2);
            switch (blockType)
            {
                case 0:
                    InflateStoredBlock(ref reader, output, ref outPos);
                    break;
                case 1:
                    InflateHuffmanBlock(ref reader, output, ref outPos, FixedLiteralTree, FixedDistanceTree);
                    break;
                case 2:
                    ReadDynamicTrees(ref reader, out Huffman literalTree, out Huffman distanceTree);
                    InflateHuffmanBlock(ref reader, output, ref outPos, literalTree, distanceTree);
                    break;
                default:
                    throw new InvalidDataException("PNG: invalid deflate block type 3.");
            }
        }
        while (!final);

        reader.AlignToByte();
        uint expectedAdler = 0;
        for (int i = 0; i < 4; i++)
        {
            expectedAdler = (expectedAdler << 8) | (uint)reader.ReadBits(8);
        }

        if (outPos != expectedLength)
        {
            throw new InvalidDataException($"PNG: decompressed image data size {outPos} does not match the expected {expectedLength} bytes.");
        }

        if (Adler32(output) != expectedAdler)
        {
            throw new InvalidDataException("PNG: zlib Adler-32 checksum mismatch.");
        }

        return output;
    }

    private static void InflateStoredBlock(ref BitReader reader, byte[] output, ref int outPos)
    {
        reader.AlignToByte();
        int len = (int)reader.ReadBits(16);
        int nlen = (int)reader.ReadBits(16);
        if ((len ^ 0xFFFF) != nlen)
        {
            throw new InvalidDataException("PNG: invalid stored deflate block length.");
        }

        if (len > output.Length - outPos)
        {
            throw new InvalidDataException("PNG: decompressed image data is larger than expected.");
        }

        int read = reader.ReadAlignedBytes(output.AsSpan(outPos, len));
        if (read != len)
        {
            throw new InvalidDataException("PNG: unexpected end of compressed image data.");
        }

        outPos += len;
    }

    private static void InflateHuffmanBlock(ref BitReader reader, byte[] output, ref int outPos, Huffman literalTree, Huffman distanceTree)
    {
        while (true)
        {
            int symbol = literalTree.Decode(ref reader);
            if (symbol < 256)
            {
                if (outPos >= output.Length)
                {
                    throw new InvalidDataException("PNG: decompressed image data is larger than expected.");
                }

                output[outPos++] = (byte)symbol;
                continue;
            }

            if (symbol == 256)
            {
                return;
            }

            int lengthCode = symbol - 257;
            if (lengthCode >= LengthBase.Length)
            {
                throw new InvalidDataException($"PNG: invalid literal/length code {symbol}.");
            }

            int length = LengthBase[lengthCode] + (int)reader.ReadBits(LengthExtra[lengthCode]);
            int distanceCode = distanceTree.Decode(ref reader);
            if (distanceCode >= DistanceBase.Length)
            {
                throw new InvalidDataException($"PNG: invalid distance code {distanceCode}.");
            }

            int distance = DistanceBase[distanceCode] + (int)reader.ReadBits(DistanceExtra[distanceCode]);
            if (distance > outPos)
            {
                throw new InvalidDataException("PNG: deflate distance points before the start of the output.");
            }

            if (length > output.Length - outPos)
            {
                throw new InvalidDataException("PNG: decompressed image data is larger than expected.");
            }

            int src = outPos - distance;
            for (int i = 0; i < length; i++)
            {
                output[outPos++] = output[src + i];
            }
        }
    }

    private static void ReadDynamicTrees(ref BitReader reader, out Huffman literalTree, out Huffman distanceTree)
    {
        int literalCount = (int)reader.ReadBits(5) + 257;
        int distanceCount = (int)reader.ReadBits(5) + 1;
        int codeLengthCount = (int)reader.ReadBits(4) + 4;
        if (literalCount > 286 || distanceCount > 30)
        {
            throw new InvalidDataException("PNG: invalid dynamic Huffman header counts.");
        }

        int[] codeLengthLengths = new int[19];
        for (int i = 0; i < codeLengthCount; i++)
        {
            codeLengthLengths[CodeLengthOrder[i]] = (int)reader.ReadBits(3);
        }

        var codeLengthTree = new Huffman(codeLengthLengths, 19);
        int total = literalCount + distanceCount;
        int[] lengths = new int[total];
        int index = 0;
        while (index < total)
        {
            int symbol = codeLengthTree.Decode(ref reader);
            if (symbol < 16)
            {
                lengths[index++] = symbol;
                continue;
            }

            int repeat;
            int value;
            if (symbol == 16)
            {
                if (index == 0)
                {
                    throw new InvalidDataException("PNG: invalid code length repeat with no previous length.");
                }

                value = lengths[index - 1];
                repeat = 3 + (int)reader.ReadBits(2);
            }
            else if (symbol == 17)
            {
                value = 0;
                repeat = 3 + (int)reader.ReadBits(3);
            }
            else
            {
                value = 0;
                repeat = 11 + (int)reader.ReadBits(7);
            }

            if (index + repeat > total)
            {
                throw new InvalidDataException("PNG: dynamic Huffman code lengths overflow.");
            }

            for (int i = 0; i < repeat; i++)
            {
                lengths[index++] = value;
            }
        }

        if (lengths[256] == 0)
        {
            throw new InvalidDataException("PNG: dynamic Huffman tree has no end-of-block code.");
        }

        literalTree = new Huffman(lengths.AsSpan(0, literalCount), literalCount);
        distanceTree = new Huffman(lengths.AsSpan(literalCount, distanceCount), distanceCount);
    }

    private static Huffman CreateFixedLiteralTree()
    {
        int[] lengths = new int[288];
        for (int i = 0; i < 144; i++)
        {
            lengths[i] = 8;
        }

        for (int i = 144; i < 256; i++)
        {
            lengths[i] = 9;
        }

        for (int i = 256; i < 280; i++)
        {
            lengths[i] = 7;
        }

        for (int i = 280; i < 288; i++)
        {
            lengths[i] = 8;
        }

        return new Huffman(lengths, 288);
    }

    private static Huffman CreateFixedTree(int symbolCount, int length)
    {
        int[] lengths = new int[symbolCount];
        Array.Fill(lengths, length);
        return new Huffman(lengths, symbolCount);
    }

    private static uint Adler32(byte[] data)
    {
        uint a = 1;
        uint b = 0;
        int i = 0;
        while (i < data.Length)
        {
            int chunk = Math.Min(data.Length - i, 5552);
            int end = i + chunk;
            for (; i < end; i++)
            {
                a += data[i];
                b += a;
            }

            a %= 65521;
            b %= 65521;
        }

        return (b << 16) | a;
    }

    private sealed class Huffman
    {
        private readonly int[] _count = new int[16];
        private readonly int[] _symbol;

        public Huffman(int[] lengths, int symbolCount)
            : this(lengths.AsSpan(0, symbolCount), symbolCount)
        {
        }

        public Huffman(ReadOnlySpan<int> lengths, int symbolCount)
        {
            _symbol = new int[symbolCount];
            Span<int> offsets = stackalloc int[16];
            for (int i = 0; i < symbolCount; i++)
            {
                int len = lengths[i];
                if (len is < 0 or > 15)
                {
                    throw new InvalidDataException("PNG: invalid Huffman code length.");
                }

                _count[len]++;
            }

            _count[0] = 0;
            int left = 1;
            for (int len = 1; len <= 15; len++)
            {
                left <<= 1;
                left -= _count[len];
                if (left < 0)
                {
                    throw new InvalidDataException("PNG: over-subscribed Huffman code lengths.");
                }
            }

            offsets[1] = 0;
            for (int len = 1; len < 15; len++)
            {
                offsets[len + 1] = offsets[len] + _count[len];
            }

            for (int symbol = 0; symbol < symbolCount; symbol++)
            {
                int len = lengths[symbol];
                if (len != 0)
                {
                    _symbol[offsets[len]++] = symbol;
                }
            }
        }

        public int Decode(ref BitReader reader)
        {
            int code = 0;
            int first = 0;
            int index = 0;
            for (int len = 1; len <= 15; len++)
            {
                code |= reader.ReadBits(1);
                int count = _count[len];
                if (code - count < first)
                {
                    return _symbol[index + (code - first)];
                }

                index += count;
                first = (first + count) << 1;
                code <<= 1;
            }

            throw new InvalidDataException("PNG: invalid Huffman code in compressed image data.");
        }
    }

    private ref struct BitReader
    {
        private readonly ReadOnlySpan<byte> _data;
        private int _bytePos;
        private ulong _bitBuf;
        private int _bitCount;

        public BitReader(ReadOnlySpan<byte> data, int bytePos)
        {
            _data = data;
            _bytePos = bytePos;
            _bitBuf = 0;
            _bitCount = 0;
        }

        public int ReadBits(int count)
        {
            if (count == 0)
            {
                return 0;
            }

            while (_bitCount < count)
            {
                if (_bytePos >= _data.Length)
                {
                    throw new InvalidDataException("PNG: unexpected end of compressed image data.");
                }

                _bitBuf |= (ulong)_data[_bytePos++] << _bitCount;
                _bitCount += 8;
            }

            int value = (int)(_bitBuf & ((1UL << count) - 1));
            _bitBuf >>= count;
            _bitCount -= count;
            return value;
        }

        public void AlignToByte()
        {
            int drop = _bitCount & 7;
            _bitBuf >>= drop;
            _bitCount -= drop;
        }

        public int ReadAlignedBytes(Span<byte> destination)
        {
            AlignToByte();
            int written = 0;
            while (_bitCount >= 8 && written < destination.Length)
            {
                destination[written++] = (byte)_bitBuf;
                _bitBuf >>= 8;
                _bitCount -= 8;
            }

            int available = Math.Min(destination.Length - written, _data.Length - _bytePos);
            if (available > 0)
            {
                _data.Slice(_bytePos, available).CopyTo(destination[written..]);
                _bytePos += available;
                written += available;
            }

            return written;
        }
    }
}
