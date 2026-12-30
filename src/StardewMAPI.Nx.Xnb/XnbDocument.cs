using System.Buffers.Binary;

namespace StardewMAPI.Nx.Xnb;

/// <summary>One entry of the XNB type-reader table (name plus reader version).</summary>
/// <param name="Name">The full reader string as stored in the XNB (may be assembly qualified).</param>
/// <param name="Version">The per-reader version int32 stored after the name (usually 0).</param>
public sealed record XnbTypeReaderInfo(string Name, int Version)
{
    /// <summary>Reader type name without the assembly qualification.</summary>
    public string TypeName => XnbTypeNames.GetTypeName(Name);

    /// <summary>Assembly qualification (for example <c>MonoGame.Framework, Version=3.8.0.1641, ...</c>), if any.</summary>
    public string? AssemblyQualification => XnbTypeNames.GetAssemblyQualification(Name);
}

/// <summary>Header fields of a primary <c>Texture2D</c> payload.</summary>
public sealed record XnbTextureInfo
{
    /// <summary>Raw <c>SurfaceFormat</c> enum value.</summary>
    public required int SurfaceFormatId { get; init; }

    /// <summary>Friendly <c>SurfaceFormat</c> name.</summary>
    public string SurfaceFormatName => XnbSurfaceFormats.GetName(SurfaceFormatId);

    /// <summary>Texture width in pixels.</summary>
    public required int Width { get; init; }

    /// <summary>Texture height in pixels.</summary>
    public required int Height { get; init; }

    /// <summary>Number of mip levels stored in the XNB.</summary>
    public required int LevelCount { get; init; }
}

/// <summary>MonoGame <c>SurfaceFormat</c> enum names as compiled into MonoGame 3.8.6.1.</summary>
public static class XnbSurfaceFormats
{
    /// <summary>Returns the <c>SurfaceFormat</c> name for a raw enum value.</summary>
    public static string GetName(int surfaceFormat) => surfaceFormat switch
    {
        0 => "Color",
        1 => "Bgr565",
        2 => "Bgra5551",
        3 => "Bgra4444",
        4 => "Dxt1",
        5 => "Dxt3",
        6 => "Dxt5",
        7 => "NormalizedByte2",
        8 => "NormalizedByte4",
        9 => "Rgba1010102",
        10 => "Rg32",
        11 => "Rgba64",
        12 => "Alpha8",
        13 => "Single",
        14 => "Vector2",
        15 => "Vector4",
        16 => "HalfSingle",
        17 => "HalfVector2",
        18 => "HalfVector4",
        19 => "HdrBlendable",
        _ => $"Unknown ({surfaceFormat})",
    };
}

/// <summary>
/// Parsed XNB document: container header, reader table, primary object identity and the
/// type-specific header fields this audit needs (Texture2D and Effect).
/// </summary>
public sealed record XnbDocument
{
    private const int MaxReaderCount = 4096;
    private const int MaxDecompressedSize = XnbPayloadDecompressor.MaxDecompressedSize;

    /// <summary>Parsed container header.</summary>
    public required XnbHeader Header { get; init; }

    /// <summary>Type-reader table in file order.</summary>
    public required IReadOnlyList<XnbTypeReaderInfo> TypeReaders { get; init; }

    /// <summary>Number of shared resources following the primary object.</summary>
    public required int SharedResourceCount { get; init; }

    /// <summary>1-based index of the primary object's type reader (0 when the primary object is null).</summary>
    public required int PrimaryReaderIndex { get; init; }

    /// <summary>Full reader string of the primary object, or <see langword="null"/> when none.</summary>
    public string? PrimaryReaderName => PrimaryReaderIndex >= 1 && PrimaryReaderIndex <= TypeReaders.Count
        ? TypeReaders[PrimaryReaderIndex - 1].Name
        : null;

    /// <summary>Reader type name of the primary object without assembly qualification.</summary>
    public string? PrimaryReaderTypeName => PrimaryReaderName is null ? null : XnbTypeNames.GetTypeName(PrimaryReaderName);

    /// <summary>Parsed Texture2D header when the primary object is a Texture2D; otherwise <see langword="null"/>.</summary>
    public XnbTextureInfo? Texture { get; init; }

    /// <summary>Parsed MGFX header when the primary object is an Effect; otherwise <see langword="null"/>.</summary>
    public MgfxHeader? Effect { get; init; }

    /// <summary>Reads and parses an XNB file from disk.</summary>
    public static Result<XnbDocument> Read(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
        {
            return Result<XnbDocument>.Fail("XNB file path is required.");
        }

        if (!File.Exists(filePath))
        {
            return Result<XnbDocument>.Fail($"XNB file not found: {filePath}");
        }

        try
        {
            return Read(File.ReadAllBytes(filePath));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Result<XnbDocument>.Fail($"Unable to read XNB file '{filePath}': {ex.Message}");
        }
    }

    /// <summary>Parses an in-memory XNB file (header and payload).</summary>
    public static Result<XnbDocument> Read(byte[] fileBytes)
    {
        ArgumentNullException.ThrowIfNull(fileBytes);

        Result<XnbHeader> headerResult = XnbHeader.Parse(fileBytes);
        if (headerResult.IsFailure)
        {
            return Result<XnbDocument>.Fail(headerResult.Error!);
        }

        XnbHeader header = headerResult.Value;
        Result<byte[]> payloadResult = DecompressPayload(fileBytes, header);
        if (payloadResult.IsFailure)
        {
            return Result<XnbDocument>.Fail(payloadResult.Error!);
        }

        return ParsePayload(payloadResult.Value, header);
    }

    /// <summary>Decompresses the payload of an XNB file whose header has already been parsed.</summary>
    internal static Result<byte[]> DecompressPayload(byte[] fileBytes, XnbHeader header)
    {
        if (header.DeclaredSize < (uint)header.HeaderSize)
        {
            return Result<byte[]>.Fail($"Declared XNB size {header.DeclaredSize} is smaller than its {header.HeaderSize}-byte header.");
        }

        if (header.DeclaredSize > fileBytes.Length)
        {
            return Result<byte[]>.Fail($"Declared XNB size {header.DeclaredSize} exceeds the file length {fileBytes.Length}.");
        }

        if (header.DecompressedSize > MaxDecompressedSize)
        {
            return Result<byte[]>.Fail($"Declared decompressed size {header.DecompressedSize} exceeds the {MaxDecompressedSize}-byte audit limit.");
        }

        int compressedPayloadSize = (int)header.DeclaredSize - header.HeaderSize;
        return header.Compression switch
        {
            XnbCompression.None => Result<byte[]>.Ok(fileBytes[header.HeaderSize..(int)header.DeclaredSize]),
            XnbCompression.Lzx => XnbPayloadDecompressor.DecompressLzx(
                fileBytes,
                header.HeaderSize,
                compressedPayloadSize,
                (int)header.DecompressedSize),
            XnbCompression.Lz4 => XnbPayloadDecompressor.DecompressLz4(
                fileBytes,
                header.HeaderSize,
                compressedPayloadSize,
                (int)header.DecompressedSize),
            _ => Result<byte[]>.Fail($"Unsupported XNB compression flags 0x{header.Flags:X2}."),
        };
    }

    private static Result<XnbDocument> ParsePayload(byte[] payload, XnbHeader header)
    {
        var reader = new XnbPayloadReader(payload);

        if (!reader.TryRead7BitEncodedInt(out int readerCount) || readerCount < 0 || readerCount > MaxReaderCount)
        {
            return Result<XnbDocument>.Fail("Invalid XNB type-reader count.");
        }

        var typeReaders = new List<XnbTypeReaderInfo>(readerCount);
        for (int i = 0; i < readerCount; i++)
        {
            if (!reader.TryReadString(out string name))
            {
                return Result<XnbDocument>.Fail($"Truncated XNB type-reader name for reader {i}.");
            }

            if (!reader.TryReadInt32(out int version))
            {
                return Result<XnbDocument>.Fail($"Truncated XNB type-reader version for reader {i}.");
            }

            typeReaders.Add(new XnbTypeReaderInfo(name, version));
        }

        if (!reader.TryRead7BitEncodedInt(out int sharedResourceCount) || sharedResourceCount < 0)
        {
            return Result<XnbDocument>.Fail("Invalid XNB shared-resource count.");
        }

        if (!reader.TryRead7BitEncodedInt(out int primaryReaderIndex) || primaryReaderIndex < 0 || primaryReaderIndex > readerCount)
        {
            return Result<XnbDocument>.Fail("Invalid XNB primary type-reader index.");
        }

        string? primaryReaderName = primaryReaderIndex >= 1 ? typeReaders[primaryReaderIndex - 1].Name : null;
        string? primaryTypeName = primaryReaderName is null ? null : XnbTypeNames.GetTypeName(primaryReaderName);

        XnbTextureInfo? texture = null;
        MgfxHeader? effect = null;

        if (primaryTypeName == "Microsoft.Xna.Framework.Content.Texture2DReader")
        {
            if (!reader.TryReadInt32(out int surfaceFormat)
                || !reader.TryReadInt32(out int width)
                || !reader.TryReadInt32(out int height)
                || !reader.TryReadInt32(out int levelCount))
            {
                return Result<XnbDocument>.Fail("Truncated Texture2D payload header.");
            }

            texture = new XnbTextureInfo
            {
                SurfaceFormatId = surfaceFormat,
                Width = width,
                Height = height,
                LevelCount = levelCount,
            };
        }
        else if (primaryTypeName == "Microsoft.Xna.Framework.Content.EffectReader")
        {
            if (!reader.TryReadInt32(out int dataSize) || dataSize < 0)
            {
                return Result<XnbDocument>.Fail("Truncated EffectReader size prefix.");
            }

            effect = ParseMgfxHeader(ref reader, dataSize);
        }

        return Result<XnbDocument>.Ok(new XnbDocument
        {
            Header = header,
            TypeReaders = typeReaders,
            SharedResourceCount = sharedResourceCount,
            PrimaryReaderIndex = primaryReaderIndex,
            Texture = texture,
            Effect = effect,
        });
    }

    private static MgfxHeader ParseMgfxHeader(ref XnbPayloadReader reader, int dataSize)
    {
        if (dataSize < 10 || !reader.TryReadBytes(10, out ReadOnlySpan<byte> headerBytes))
        {
            return new MgfxHeader
            {
                DataSize = dataSize,
                Signature = string.Empty,
                Version = 0,
                ProfileId = 0,
                EffectKey = 0,
            };
        }

        string signature = System.Text.Encoding.ASCII.GetString(headerBytes[..4]);
        int version = headerBytes[4];
        int profileId = headerBytes[5];
        int effectKey = BinaryPrimitives.ReadInt32LittleEndian(headerBytes.Slice(6, 4));

        return new MgfxHeader
        {
            DataSize = dataSize,
            Signature = signature,
            Version = version,
            ProfileId = profileId,
            EffectKey = effectKey,
        };
    }
}
