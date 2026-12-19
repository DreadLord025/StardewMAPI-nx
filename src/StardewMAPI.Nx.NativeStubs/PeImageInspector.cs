using System.Buffers.Binary;

namespace StardewMAPI.Nx.NativeStubs;

/// <summary>Detects whether a file is a PE image with CLI (managed) metadata, without loading it as an assembly.</summary>
public static class PeImageInspector
{
    private const int DosHeaderSize = 0x40;
    private const int CoffHeaderSize = 24;
    private const int ComDescriptorDirectoryIndex = 14;

    /// <summary>Checks whether the file at <paramref name="path"/> is a PE image whose optional header has a CLI header data directory.</summary>
    /// <param name="path">Path of the file to inspect.</param>
    /// <returns><see langword="true"/> when the file looks like a managed PE image; <see langword="false"/> for native or non-PE files.</returns>
    public static bool HasCliMetadata(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        return HasCliMetadata(File.ReadAllBytes(path));
    }

    /// <summary>
    /// Checks whether <paramref name="image"/> is a PE32/PE32+ image with a non-empty CLI header (COM descriptor) data directory entry.
    /// Never throws for malformed bytes: truncated, non-PE or out-of-range headers return <see langword="false"/>.
    /// </summary>
    /// <param name="image">Raw file bytes.</param>
    /// <returns><see langword="true"/> when a CLI metadata header is advertised.</returns>
    public static bool HasCliMetadata(ReadOnlySpan<byte> image)
    {
        if (image.Length < DosHeaderSize || image[0] != 'M' || image[1] != 'Z')
        {
            return false;
        }

        int peOffset = BinaryPrimitives.ReadInt32LittleEndian(image[0x3C..]);
        if (peOffset < DosHeaderSize || peOffset > image.Length - CoffHeaderSize)
        {
            return false;
        }

        ReadOnlySpan<byte> pe = image[peOffset..];
        if (pe[0] != 'P' || pe[1] != 'E' || pe[2] != 0 || pe[3] != 0)
        {
            return false;
        }

        // COFF header: SizeOfOptionalHeader is at offset 20 from the PE signature.
        ushort sizeOfOptionalHeader = BinaryPrimitives.ReadUInt16LittleEndian(pe[20..]);
        if (sizeOfOptionalHeader < 2)
        {
            return false;
        }

        ReadOnlySpan<byte> optional = pe[CoffHeaderSize..];
        int available = Math.Min(sizeOfOptionalHeader, optional.Length);

        ushort magic = BinaryPrimitives.ReadUInt16LittleEndian(optional);
        int dataDirectoryOffset = magic switch
        {
            0x10B => 96,  // PE32
            0x20B => 112, // PE32+
            _ => -1,
        };

        if (dataDirectoryOffset < 0 || dataDirectoryOffset > available)
        {
            return false;
        }

        // NumberOfRvaAndSizes immediately precedes the data directories.
        if (available < dataDirectoryOffset)
        {
            return false;
        }

        int numberOfDirectories = BinaryPrimitives.ReadInt32LittleEndian(optional[(dataDirectoryOffset - 4)..]);
        if (numberOfDirectories <= ComDescriptorDirectoryIndex)
        {
            return false;
        }

        int comDirectoryOffset = dataDirectoryOffset + (ComDescriptorDirectoryIndex * 8);
        if (comDirectoryOffset + 8 > available)
        {
            return false;
        }

        uint rva = BinaryPrimitives.ReadUInt32LittleEndian(optional[comDirectoryOffset..]);
        uint size = BinaryPrimitives.ReadUInt32LittleEndian(optional[(comDirectoryOffset + 4)..]);
        return rva != 0 && size != 0;
    }
}
