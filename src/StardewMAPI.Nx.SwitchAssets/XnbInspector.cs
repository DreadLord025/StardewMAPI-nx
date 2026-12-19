using System.Buffers.Binary;

namespace StardewMAPI.Nx.SwitchAssets;

/// <summary>Compression scheme indicated by the XNB header flags.</summary>
public enum XnbCompression
{
    /// <summary>No compression flag is set.</summary>
    None,

    /// <summary>LZX (XNA / MonoGame flag 0x80).</summary>
    Lzx,

    /// <summary>LZ4 (MonoGame flag 0x40).</summary>
    Lz4,

    /// <summary>Both compression bits are set, which is not a recognized combination.</summary>
    Unknown,
}

/// <summary>Parsed XNB file header. Parsing never decompresses the asset body.</summary>
public sealed record XnbHeader
{
    /// <summary>Full path of the inspected file.</summary>
    public required string FilePath { get; init; }

    /// <summary>Actual file size on disk.</summary>
    public required long ActualFileSize { get; init; }

    /// <summary>Raw target platform byte at offset 3.</summary>
    public required byte Platform { get; init; }

    /// <summary>Printable platform identifier (for example <c>w</c> or <c>S</c>) or hex for control bytes.</summary>
    public string PlatformIdentifier => Platform is >= 32 and < 127
        ? ((char)Platform).ToString()
        : $"0x{Platform:X2}";

    /// <summary>Human-readable target platform guess derived from the platform byte.</summary>
    public required string TargetGuess { get; init; }

    /// <summary>XNB format version byte (normally 4 or 5).</summary>
    public required byte Version { get; init; }

    /// <summary>Raw header flag byte.</summary>
    public required byte Flags { get; init; }

    /// <summary>True when bit 0x01 (HiDef profile) is set.</summary>
    public bool IsHiDef => (Flags & XnbInspector.FlagHiDef) != 0;

    /// <summary>True when any compression flag is set.</summary>
    public required bool IsCompressed { get; init; }

    /// <summary>Compression scheme decoded from the flag bits.</summary>
    public required XnbCompression Compression { get; init; }

    /// <summary>
    /// The uint32 at offset 6: the declared total file size in bytes (header included).
    /// For uncompressed files this also equals <see cref="DecompressedSize"/>.
    /// </summary>
    public required uint CompressedSize { get; init; }

    /// <summary>
    /// The declared uncompressed payload size. It comes from the extra uint32 at offset 10
    /// for compressed files and equals <see cref="CompressedSize"/> for uncompressed files.
    /// </summary>
    public required uint DecompressedSize { get; init; }

    /// <summary>True when the declared total file size equals the actual file size.</summary>
    public required bool DeclaredSizeMatchesFile { get; init; }
}

/// <summary>Inspects XNB headers without decompressing any payload.</summary>
public static class XnbInspector
{
    /// <summary>Minimum uncompressed XNB header size.</summary>
    public const int MinimumHeaderSize = 10;

    /// <summary>XNB header size when a compression flag is present.</summary>
    public const int CompressedHeaderSize = 14;

    /// <summary>HiDef profile flag.</summary>
    public const byte FlagHiDef = 0x01;

    /// <summary>LZ4 compression flag used by MonoGame.</summary>
    public const byte FlagLz4 = 0x40;

    /// <summary>LZX compression flag used by XNA and MonoGame.</summary>
    public const byte FlagLzx = 0x80;

    private const byte CompressionMask = FlagLz4 | FlagLzx;

    /// <summary>
    /// Reads and parses the XNB header from a file. The payload is never read or decompressed.
    /// </summary>
    public static Result<XnbHeader> Inspect(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
        {
            return Result<XnbHeader>.Fail("XNB file path is required.");
        }

        if (!File.Exists(filePath))
        {
            return Result<XnbHeader>.Fail($"XNB file not found: {filePath}");
        }

        try
        {
            string fullPath = Path.GetFullPath(filePath);
            using var stream = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.Read);
            long actualFileSize = stream.Length;

            Span<byte> buffer = stackalloc byte[CompressedHeaderSize];
            int totalRead = 0;
            while (totalRead < buffer.Length)
            {
                int read = stream.Read(buffer[totalRead..]);
                if (read == 0)
                {
                    break;
                }

                totalRead += read;
            }

            return ParseHeader(buffer[..totalRead], fullPath, actualFileSize);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Result<XnbHeader>.Fail($"Unable to read XNB file '{filePath}': {ex.Message}");
        }
    }

    /// <summary>Parses an in-memory header, primarily useful for diagnostics and tests.</summary>
    public static Result<XnbHeader> Inspect(
        ReadOnlySpan<byte> headerBytes,
        string sourceName = "<memory>",
        long? actualFileSize = null)
    {
        return ParseHeader(headerBytes, sourceName, actualFileSize ?? headerBytes.Length);
    }

    /// <summary>Guesses the target platform from a raw XNB platform byte.</summary>
    public static string GuessTarget(byte platform) => platform switch
    {
        (byte)'w' => "Windows (XNA / DirectX)",
        (byte)'x' => "Xbox 360",
        (byte)'i' => "iOS",
        (byte)'a' => "Android",
        (byte)'d' => "DesktopGL",
        (byte)'X' => "macOS",
        (byte)'n' => "NativeClient",
        (byte)'r' => "Raspberry Pi",
        (byte)'P' => "PlayStation 4",
        (byte)'5' => "PlayStation 5",
        (byte)'O' => "Xbox One",
        (byte)'S' => "Nintendo Switch",
        (byte)'b' => "WebAssembly / Bridge.NET",
        (byte)'V' => "DesktopVK",
        (byte)'G' => "Windows DirectX 12",
        (byte)'s' => "Xbox Series",
        (byte)'U' => "Nintendo Switch 2",
        (byte)'W' => "Windows Store",
        (byte)'M' => "Windows Phone 8",
        (byte)'m' => "Windows Phone 7",
        (byte)'p' => "PlayStation Mobile",
        (byte)'v' => "PlayStation Vita",
        (byte)'g' => "Windows (OpenGL)",
        (byte)'l' => "Linux",
        _ => $"Unknown (0x{platform:X2})",
    };

    private static Result<XnbHeader> ParseHeader(ReadOnlySpan<byte> bytes, string filePath, long actualFileSize)
    {
        if (bytes.Length < 3 || bytes[0] != (byte)'X' || bytes[1] != (byte)'N' || bytes[2] != (byte)'B')
        {
            return Result<XnbHeader>.Fail($"Not a valid XNB file '{filePath}': missing 'XNB' magic.");
        }

        if (bytes.Length < MinimumHeaderSize)
        {
            return Result<XnbHeader>.Fail(
                $"Truncated XNB header in '{filePath}': expected at least {MinimumHeaderSize} bytes, found {bytes.Length}.");
        }

        byte platform = bytes[3];
        byte version = bytes[4];
        byte flags = bytes[5];
        uint compressedSize = BinaryPrimitives.ReadUInt32LittleEndian(bytes.Slice(6, 4));

        XnbCompression compression = (flags & CompressionMask) switch
        {
            0 => XnbCompression.None,
            FlagLz4 => XnbCompression.Lz4,
            FlagLzx => XnbCompression.Lzx,
            _ => XnbCompression.Unknown,
        };

        bool isCompressed = compression != XnbCompression.None;
        uint decompressedSize = compressedSize;
        if (isCompressed)
        {
            if (bytes.Length < CompressedHeaderSize)
            {
                return Result<XnbHeader>.Fail(
                    $"Truncated compressed XNB header in '{filePath}': expected at least {CompressedHeaderSize} bytes, found {bytes.Length}.");
            }

            decompressedSize = BinaryPrimitives.ReadUInt32LittleEndian(bytes.Slice(10, 4));
        }

        return Result<XnbHeader>.Ok(new XnbHeader
        {
            FilePath = filePath,
            ActualFileSize = actualFileSize,
            Platform = platform,
            TargetGuess = GuessTarget(platform),
            Version = version,
            Flags = flags,
            IsCompressed = isCompressed,
            Compression = compression,
            CompressedSize = compressedSize,
            DecompressedSize = decompressedSize,
            DeclaredSizeMatchesFile = actualFileSize == compressedSize,
        });
    }
}
