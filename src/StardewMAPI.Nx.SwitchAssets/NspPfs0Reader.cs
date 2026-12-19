using System.Buffers.Binary;
using System.Text;

namespace StardewMAPI.Nx.SwitchAssets;

/// <summary>One file entry in a PFS0 container (for example an NSP's NCA, ticket or certificate).</summary>
/// <param name="Name">File name from the PFS0 string table.</param>
/// <param name="Offset">Data offset relative to the PFS0 data area.</param>
/// <param name="Size">File size in bytes.</param>
/// <param name="DataOffset">Absolute offset in the container file where the data starts.</param>
public sealed record NspFileEntry(string Name, ulong Offset, ulong Size, ulong DataOffset)
{
    /// <summary>True when the entry name ends in <c>.nca</c>.</summary>
    public bool IsNca => Name.EndsWith(".nca", StringComparison.OrdinalIgnoreCase);
}

/// <summary>Parsed PFS0 container header and file table (no decryption or extraction).</summary>
/// <param name="FilePath">Full path of the inspected container.</param>
/// <param name="FileSize">Actual container file size in bytes.</param>
/// <param name="FileCount">Number of entries declared by the header.</param>
/// <param name="StringTableSize">Size of the string table in bytes.</param>
/// <param name="Reserved">Reserved header field (normally zero).</param>
/// <param name="DataOffset">Absolute offset where the PFS0 data area begins.</param>
/// <param name="Files">Parsed file entries in table order.</param>
public sealed record NspInfo(
    string FilePath,
    long FileSize,
    uint FileCount,
    uint StringTableSize,
    uint Reserved,
    ulong DataOffset,
    IReadOnlyList<NspFileEntry> Files)
{
    /// <summary>Number of entries whose name ends in <c>.nca</c>.</summary>
    public int NcaCount => Files.Count(file => file.IsNca);
}

/// <summary>
/// Reads the unencrypted PFS0 header and file table used by Nintendo Switch NSP files.
/// It performs bounds checks and never decrypts NCAs or reads title keys.
/// </summary>
public static class NspPfs0Reader
{
    /// <summary>PFS0 header size in bytes.</summary>
    public const int HeaderSize = 0x10;

    /// <summary>PFS0 file entry size in bytes.</summary>
    public const int EntrySize = 0x18;

    private const uint MaxFileCount = 1_000_000;
    private const int MaxNameLength = 4096;

    private static readonly UTF8Encoding StrictUtf8 = new(
        encoderShouldEmitUTF8Identifier: false,
        throwOnInvalidBytes: true);

    /// <summary>Parses the PFS0 container header and file table of an NSP file.</summary>
    public static Result<NspInfo> Read(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
        {
            return Result<NspInfo>.Fail("NSP file path is required.");
        }

        if (!File.Exists(filePath))
        {
            return Result<NspInfo>.Fail($"NSP file not found: {filePath}");
        }

        try
        {
            string fullPath = Path.GetFullPath(filePath);
            using var stream = new FileStream(
                fullPath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                bufferSize: 4096,
                FileOptions.RandomAccess);

            long fileLength = stream.Length;
            if (fileLength < HeaderSize)
            {
                return Result<NspInfo>.Fail(
                    $"File is too small to be an NSP/PFS0 container ({fileLength} bytes; need at least {HeaderSize}).");
            }

            Span<byte> header = stackalloc byte[HeaderSize];
            stream.Position = 0;
            if (!TryReadExactly(stream, header))
            {
                return Result<NspInfo>.Fail("Unexpected end of file while reading the PFS0 header.");
            }

            if (header[0] != (byte)'P' || header[1] != (byte)'F' || header[2] != (byte)'S' || header[3] != (byte)'0')
            {
                return Result<NspInfo>.Fail("Not a PFS0 container: expected 'PFS0' magic bytes.");
            }

            uint fileCount = BinaryPrimitives.ReadUInt32LittleEndian(header[4..8]);
            uint stringTableSize = BinaryPrimitives.ReadUInt32LittleEndian(header[8..12]);
            uint reserved = BinaryPrimitives.ReadUInt32LittleEndian(header[12..16]);

            if (fileCount > MaxFileCount)
            {
                return Result<NspInfo>.Fail($"PFS0 file count ({fileCount}) is implausibly large and was rejected.");
            }

            ulong fileLengthUnsigned = (ulong)fileLength;
            ulong entriesSize = (ulong)fileCount * EntrySize;
            if (entriesSize > fileLengthUnsigned - HeaderSize)
            {
                return Result<NspInfo>.Fail(
                    $"PFS0 entry table ({fileCount} entries) does not fit in the file ({fileLength} bytes).");
            }

            ulong stringTableStart = HeaderSize + entriesSize;
            if (stringTableSize > fileLengthUnsigned - stringTableStart)
            {
                return Result<NspInfo>.Fail(
                    $"PFS0 string table ({stringTableSize} bytes) does not fit in the file ({fileLength} bytes).");
            }

            ulong dataStart = stringTableStart + stringTableSize;
            ulong dataAreaSize = fileLengthUnsigned - dataStart;
            var entries = new List<NspFileEntry>((int)Math.Min(fileCount, 4096u));
            byte[] entryBuffer = new byte[EntrySize];

            for (uint index = 0; index < fileCount; index++)
            {
                stream.Position = HeaderSize + ((long)index * EntrySize);
                if (!TryReadExactly(stream, entryBuffer))
                {
                    return Result<NspInfo>.Fail($"Unexpected end of file while reading PFS0 entry {index}.");
                }

                ulong offset = BinaryPrimitives.ReadUInt64LittleEndian(entryBuffer.AsSpan(0, 8));
                ulong size = BinaryPrimitives.ReadUInt64LittleEndian(entryBuffer.AsSpan(8, 8));
                uint nameOffset = BinaryPrimitives.ReadUInt32LittleEndian(entryBuffer.AsSpan(16, 4));

                Result<string> nameResult = ReadName(stream, stringTableStart, stringTableSize, nameOffset);
                if (nameResult.IsFailure)
                {
                    return Result<NspInfo>.Fail($"PFS0 entry {index}: {nameResult.Error}");
                }

                string name = nameResult.Value;
                if (offset > dataAreaSize)
                {
                    return Result<NspInfo>.Fail(
                        $"PFS0 entry '{name}' has data offset {offset}, beyond the data area size {dataAreaSize}.");
                }

                if (size > dataAreaSize - offset)
                {
                    return Result<NspInfo>.Fail(
                        $"PFS0 entry '{name}' has size {size}, which extends past the end of the file ({fileLength} bytes).");
                }

                entries.Add(new NspFileEntry(name, offset, size, dataStart + offset));
            }

            return Result<NspInfo>.Ok(new NspInfo(
                fullPath,
                fileLength,
                fileCount,
                stringTableSize,
                reserved,
                dataStart,
                entries));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Result<NspInfo>.Fail($"Unable to read NSP file '{filePath}': {ex.Message}");
        }
    }

    private static Result<string> ReadName(FileStream stream, ulong stringTableStart, uint stringTableSize, uint nameOffset)
    {
        if (nameOffset >= stringTableSize)
        {
            return Result<string>.Fail(
                $"name offset {nameOffset} is outside the string table ({stringTableSize} bytes).");
        }

        uint remaining = stringTableSize - nameOffset;
        int bytesToRead = (int)Math.Min(remaining, (uint)MaxNameLength + 1);
        byte[] buffer = new byte[bytesToRead];

        try
        {
            stream.Position = checked((long)(stringTableStart + nameOffset));
        }
        catch (OverflowException)
        {
            return Result<string>.Fail("name offset points outside the addressable file range.");
        }

        if (!TryReadExactly(stream, buffer))
        {
            return Result<string>.Fail("unexpected end of file while reading the name from the string table.");
        }

        int terminator = Array.IndexOf(buffer, (byte)0);
        if (terminator < 0)
        {
            return Result<string>.Fail(
                $"name is not NUL-terminated within the string table (limit {MaxNameLength} bytes).");
        }

        if (terminator == 0)
        {
            return Result<string>.Fail("name is empty.");
        }

        try
        {
            return Result<string>.Ok(StrictUtf8.GetString(buffer, 0, terminator));
        }
        catch (DecoderFallbackException)
        {
            return Result<string>.Fail("name is not valid UTF-8.");
        }
    }

    private static bool TryReadExactly(Stream stream, Span<byte> buffer)
    {
        int total = 0;
        while (total < buffer.Length)
        {
            int read = stream.Read(buffer[total..]);
            if (read == 0)
            {
                return false;
            }

            total += read;
        }

        return true;
    }
}
