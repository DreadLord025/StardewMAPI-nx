using System.Buffers.Binary;

namespace StardewMAPI.Nx.Xnb;

/// <summary>Compression scheme indicated by the XNB header flags.</summary>
public enum XnbCompression
{
    /// <summary>No compression flag is set; the payload starts directly after the 10-byte header.</summary>
    None,

    /// <summary>LZX compression (XNA / MonoGame flag 0x80).</summary>
    Lzx,

    /// <summary>LZ4 compression (MonoGame flag 0x40).</summary>
    Lz4,

    /// <summary>Both compression bits are set, which is not a recognized combination.</summary>
    Unknown,
}

/// <summary>XNB container constants shared by the header parser and writer helpers.</summary>
public static class XnbFormat
{
    /// <summary>HiDef profile flag.</summary>
    public const byte FlagHiDef = 0x01;

    /// <summary>LZ4 compression flag used by MonoGame.</summary>
    public const byte FlagLz4 = 0x40;

    /// <summary>LZX compression flag used by XNA and MonoGame.</summary>
    public const byte FlagLzx = 0x80;

    /// <summary>Minimum uncompressed XNB header size.</summary>
    public const int MinimumHeaderSize = 10;

    /// <summary>XNB header size when a compression flag is present.</summary>
    public const int CompressedHeaderSize = 14;

    /// <summary>XNB format version accepted by MonoGame's ContentManager (v4 and v5).</summary>
    public const byte SupportedVersionModern = 5;

    /// <summary>Legacy XNB format version accepted by MonoGame's ContentManager.</summary>
    public const byte SupportedVersionLegacy = 4;

    /// <summary>Returns the printable platform identifier (for example <c>w</c>, <c>d</c> or <c>V</c>).</summary>
    public static string PlatformIdentifier(byte platform) => platform is >= 32 and < 127
        ? ((char)platform).ToString()
        : $"0x{platform:X2}";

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

    /// <summary>Returns a human-readable flag description such as <c>HiDef, LZX</c>.</summary>
    public static string DescribeFlags(byte flags)
    {
        var parts = new List<string>(3);
        if ((flags & FlagHiDef) != 0)
        {
            parts.Add("HiDef");
        }

        if ((flags & FlagLzx) != 0)
        {
            parts.Add("LZX");
        }

        if ((flags & FlagLz4) != 0)
        {
            parts.Add("LZ4");
        }

        return parts.Count == 0 ? "none" : string.Join(", ", parts);
    }
}

/// <summary>Parsed XNB container header (bytes 0..9 or 0..13).</summary>
public sealed record XnbHeader
{
    /// <summary>Raw target platform byte at offset 3.</summary>
    public required byte Platform { get; init; }

    /// <summary>Printable platform identifier (for example <c>w</c> or <c>d</c>).</summary>
    public string PlatformIdentifier => XnbFormat.PlatformIdentifier(Platform);

    /// <summary>Human-readable target platform guess derived from the platform byte.</summary>
    public string TargetGuess => XnbFormat.GuessTarget(Platform);

    /// <summary>XNB format version byte (normally 4 or 5).</summary>
    public required byte Version { get; init; }

    /// <summary>Raw header flag byte.</summary>
    public required byte Flags { get; init; }

    /// <summary>True when bit 0x01 (HiDef profile) is set.</summary>
    public bool IsHiDef => (Flags & XnbFormat.FlagHiDef) != 0;

    /// <summary>Compression scheme decoded from the flag bits.</summary>
    public required XnbCompression Compression { get; init; }

    /// <summary>True when any compression flag is set.</summary>
    public bool IsCompressed => Compression != XnbCompression.None;

    /// <summary>The uint32 at offset 6: the declared total XNB size in bytes (header included).</summary>
    public required uint DeclaredSize { get; init; }

    /// <summary>
    /// The declared uncompressed payload size. It comes from the extra uint32 at offset 10 for
    /// compressed files and equals <see cref="DeclaredSize"/> minus the header size otherwise.
    /// </summary>
    public required uint DecompressedSize { get; init; }

    /// <summary>Header size in bytes: 14 when compressed, 10 otherwise.</summary>
    public required int HeaderSize { get; init; }

    /// <summary>Parses an XNB header from the start of a byte buffer.</summary>
    public static Result<XnbHeader> Parse(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length < 3 || bytes[0] != (byte)'X' || bytes[1] != (byte)'N' || bytes[2] != (byte)'B')
        {
            return Result<XnbHeader>.Fail("Not a valid XNB file: missing 'XNB' magic.");
        }

        if (bytes.Length < XnbFormat.MinimumHeaderSize)
        {
            return Result<XnbHeader>.Fail(
                $"Truncated XNB header: expected at least {XnbFormat.MinimumHeaderSize} bytes, found {bytes.Length}.");
        }

        byte platform = bytes[3];
        byte version = bytes[4];
        byte flags = bytes[5];
        uint declaredSize = BinaryPrimitives.ReadUInt32LittleEndian(bytes.Slice(6, 4));

        XnbCompression compression = (flags & (XnbFormat.FlagLzx | XnbFormat.FlagLz4)) switch
        {
            0 => XnbCompression.None,
            XnbFormat.FlagLz4 => XnbCompression.Lz4,
            XnbFormat.FlagLzx => XnbCompression.Lzx,
            _ => XnbCompression.Unknown,
        };

        bool isCompressed = compression != XnbCompression.None;
        int headerSize = isCompressed ? XnbFormat.CompressedHeaderSize : XnbFormat.MinimumHeaderSize;
        uint decompressedSize;
        if (isCompressed)
        {
            if (bytes.Length < XnbFormat.CompressedHeaderSize)
            {
                return Result<XnbHeader>.Fail(
                    $"Truncated compressed XNB header: expected at least {XnbFormat.CompressedHeaderSize} bytes, found {bytes.Length}.");
            }

            decompressedSize = BinaryPrimitives.ReadUInt32LittleEndian(bytes.Slice(10, 4));
        }
        else
        {
            decompressedSize = declaredSize >= (uint)headerSize ? declaredSize - (uint)headerSize : 0;
        }

        return Result<XnbHeader>.Ok(new XnbHeader
        {
            Platform = platform,
            Version = version,
            Flags = flags,
            Compression = compression,
            DeclaredSize = declaredSize,
            DecompressedSize = decompressedSize,
            HeaderSize = headerSize,
        });
    }
}
