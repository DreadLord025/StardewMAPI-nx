using System.Buffers.Binary;

namespace StardewMAPI.Nx.Xnb;

/// <summary>
/// Decoded single-mip <c>Texture2D</c> XNB with <c>SurfaceFormat.Color</c> (8-bit RGBA) pixels. The original
/// payload prefix (reader table and texture header) is preserved so <see cref="EncodeUncompressed"/> can
/// write a valid, uncompressed XNB without re-encoding LZX/LZ4.
/// </summary>
public sealed record XnbTexture2D
{
    private const string Texture2DReaderType = "Microsoft.Xna.Framework.Content.Texture2DReader";
    private const int SurfaceFormatColor = 0;
    private const int MaxDimension = 16384;
    private const long MaxPixels = 64L * 1024 * 1024;

    /// <summary>Parsed container header of the source XNB.</summary>
    public required XnbHeader Header { get; init; }

    /// <summary>Raw <c>SurfaceFormat</c> enum value (only <c>0</c> / Color is supported).</summary>
    public required int SurfaceFormatId { get; init; }

    /// <summary>Texture width in pixels.</summary>
    public required int Width { get; init; }

    /// <summary>Texture height in pixels.</summary>
    public required int Height { get; init; }

    /// <summary>Top-level RGBA8 pixel bytes, row-major from the top-left pixel (length = Width * Height * 4).</summary>
    public required byte[] Pixels { get; init; }

    /// <summary>Decompressed payload bytes up to and including the top-level data-size field.</summary>
    internal byte[] PayloadPrefix { get; init; } = [];

    /// <summary>Reads and decodes a <c>Texture2D</c> XNB from disk.</summary>
    public static Result<XnbTexture2D> Read(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
        {
            return Result<XnbTexture2D>.Fail("XNB file path is required.");
        }

        if (!File.Exists(filePath))
        {
            return Result<XnbTexture2D>.Fail($"XNB file not found: {filePath}");
        }

        try
        {
            return Read(File.ReadAllBytes(filePath));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Result<XnbTexture2D>.Fail($"Unable to read XNB file '{filePath}': {ex.Message}");
        }
    }

    /// <summary>Reads and decodes a <c>Texture2D</c> XNB from memory.</summary>
    public static Result<XnbTexture2D> Read(byte[] fileBytes)
    {
        ArgumentNullException.ThrowIfNull(fileBytes);

        Result<XnbHeader> headerResult = XnbHeader.Parse(fileBytes);
        if (headerResult.IsFailure)
        {
            return Result<XnbTexture2D>.Fail(headerResult.Error!);
        }

        XnbHeader header = headerResult.Value;
        Result<byte[]> payloadResult = XnbDocument.DecompressPayload(fileBytes, header);
        if (payloadResult.IsFailure)
        {
            return Result<XnbTexture2D>.Fail(payloadResult.Error!);
        }

        return ParsePayload(payloadResult.Value, header);
    }

    /// <summary>Returns a copy of this texture with different RGBA8 pixels.</summary>
    public XnbTexture2D WithPixels(byte[] pixels)
    {
        ArgumentNullException.ThrowIfNull(pixels);
        int expected = checked(Width * Height * 4);
        if (pixels.Length != expected)
        {
            throw new ArgumentException($"Expected {expected} RGBA bytes for a {Width}x{Height} texture, got {pixels.Length}.", nameof(pixels));
        }

        return this with { Pixels = pixels };
    }

    /// <summary>
    /// Encodes this texture as an uncompressed XNB using the preserved reader table and header. Defaults to
    /// the Windows profile, XNB v5, HiDef (0x01) that the desktop MonoGame loader accepts.
    /// </summary>
    public byte[] EncodeUncompressed(
        byte platform = (byte)'w',
        byte version = XnbFormat.SupportedVersionModern,
        byte flags = XnbFormat.FlagHiDef)
    {
        if ((flags & (XnbFormat.FlagLzx | XnbFormat.FlagLz4)) != 0)
        {
            throw new ArgumentException("EncodeUncompressed requires compression flags to be clear.", nameof(flags));
        }

        int expected = checked(Width * Height * 4);
        if (Pixels.Length != expected)
        {
            throw new InvalidOperationException($"Pixel buffer length {Pixels.Length} does not match {Width}x{Height}x4 ({expected}).");
        }

        int declaredSize = checked(XnbFormat.MinimumHeaderSize + PayloadPrefix.Length + Pixels.Length);
        byte[] output = new byte[declaredSize];
        output[0] = (byte)'X';
        output[1] = (byte)'N';
        output[2] = (byte)'B';
        output[3] = platform;
        output[4] = version;
        output[5] = flags;
        BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(6, 4), (uint)declaredSize);
        PayloadPrefix.CopyTo(output, XnbFormat.MinimumHeaderSize);
        Pixels.CopyTo(output, XnbFormat.MinimumHeaderSize + PayloadPrefix.Length);
        return output;
    }

    private static Result<XnbTexture2D> ParsePayload(byte[] payload, XnbHeader header)
    {
        var reader = new XnbPayloadReader(payload);
        if (!reader.TryRead7BitEncodedInt(out int readerCount) || readerCount < 0 || readerCount > 4096)
        {
            return Result<XnbTexture2D>.Fail("Invalid XNB type-reader count.");
        }

        var readerNames = new List<string>(readerCount);
        for (int i = 0; i < readerCount; i++)
        {
            if (!reader.TryReadString(out string name) || !reader.TryReadInt32(out _))
            {
                return Result<XnbTexture2D>.Fail($"Truncated XNB type-reader entry {i}.");
            }

            readerNames.Add(name);
        }

        if (!reader.TryRead7BitEncodedInt(out int sharedResourceCount) || sharedResourceCount != 0)
        {
            return Result<XnbTexture2D>.Fail("Unsupported XNB shared-resource table (expected 0).");
        }

        if (!reader.TryRead7BitEncodedInt(out int primaryReaderIndex)
            || primaryReaderIndex < 1
            || primaryReaderIndex > readerCount)
        {
            return Result<XnbTexture2D>.Fail("Invalid XNB primary type-reader index.");
        }

        string primaryTypeName = XnbTypeNames.GetTypeName(readerNames[primaryReaderIndex - 1]);
        if (!string.Equals(primaryTypeName, Texture2DReaderType, StringComparison.Ordinal))
        {
            return Result<XnbTexture2D>.Fail($"XNB primary object is '{primaryTypeName}', not a Texture2D.");
        }

        if (!reader.TryReadInt32(out int surfaceFormat)
            || !reader.TryReadInt32(out int width)
            || !reader.TryReadInt32(out int height)
            || !reader.TryReadInt32(out int levelCount))
        {
            return Result<XnbTexture2D>.Fail("Truncated Texture2D payload header.");
        }

        if (surfaceFormat != SurfaceFormatColor)
        {
            return Result<XnbTexture2D>.Fail($"Unsupported Texture2D surface format {surfaceFormat}; only Color (0, RGBA8) is supported.");
        }

        if (width <= 0 || height <= 0 || width > MaxDimension || height > MaxDimension || (long)width * height > MaxPixels)
        {
            return Result<XnbTexture2D>.Fail($"Unsupported Texture2D dimensions {width}x{height}.");
        }

        if (levelCount != 1)
        {
            return Result<XnbTexture2D>.Fail($"Unsupported Texture2D mip level count {levelCount}; only single-mip textures are supported.");
        }

        if (!reader.TryReadInt32(out int dataSize) || dataSize < 0)
        {
            return Result<XnbTexture2D>.Fail("Truncated Texture2D level size.");
        }

        long expected = (long)width * height * 4;
        if (dataSize != expected)
        {
            return Result<XnbTexture2D>.Fail($"Texture2D level size {dataSize} does not match {width}x{height}x4 ({expected}).");
        }

        int prefixLength = payload.Length - reader.Remaining;
        if (!reader.TryReadBytes(dataSize, out ReadOnlySpan<byte> pixels))
        {
            return Result<XnbTexture2D>.Fail($"Truncated Texture2D pixel data (expected {dataSize} bytes).");
        }

        if (reader.Remaining != 0)
        {
            return Result<XnbTexture2D>.Fail($"Unexpected {reader.Remaining} trailing byte(s) after Texture2D pixel data.");
        }

        return Result<XnbTexture2D>.Ok(new XnbTexture2D
        {
            Header = header,
            SurfaceFormatId = surfaceFormat,
            Width = width,
            Height = height,
            Pixels = pixels.ToArray(),
            PayloadPrefix = payload[..prefixLength],
        });
    }
}
