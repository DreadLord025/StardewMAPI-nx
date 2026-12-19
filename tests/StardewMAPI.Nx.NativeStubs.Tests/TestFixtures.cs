using System.Buffers.Binary;

namespace StardewMAPI.Nx.NativeStubs.Tests;

/// <summary>Builds minimal PE32+ headers with or without a CLI (COM descriptor) data directory entry.</summary>
internal static class SyntheticPe
{
    public static byte[] Create(bool withCliMetadata)
    {
        byte[] image = new byte[0x400];
        image[0] = (byte)'M';
        image[1] = (byte)'Z';
        BinaryPrimitives.WriteInt32LittleEndian(image.AsSpan(0x3C), 0x80);

        Span<byte> pe = image.AsSpan(0x80);
        pe[0] = (byte)'P';
        pe[1] = (byte)'E';
        pe[2] = 0;
        pe[3] = 0;
        BinaryPrimitives.WriteUInt16LittleEndian(pe[4..], 0xAA64); // Machine: ARM64
        BinaryPrimitives.WriteUInt16LittleEndian(pe[6..], 1);      // NumberOfSections
        BinaryPrimitives.WriteUInt16LittleEndian(pe[20..], 240);   // SizeOfOptionalHeader

        Span<byte> optional = pe[24..];
        BinaryPrimitives.WriteUInt16LittleEndian(optional, 0x20B);       // PE32+
        BinaryPrimitives.WriteInt32LittleEndian(optional[108..], 16);    // NumberOfRvaAndSizes
        if (withCliMetadata)
        {
            // Data directory 14 (COM descriptor) starts at 112 + 14 * 8 = 224.
            BinaryPrimitives.WriteUInt32LittleEndian(optional[224..], 0x2000);
            BinaryPrimitives.WriteUInt32LittleEndian(optional[228..], 0x48);
        }

        return image;
    }
}

/// <summary>Expected counts for <c>FixtureNativeGame.dll</c> under the default policy.</summary>
internal static class FixtureFacts
{
    public const int ImportSites = 33;
    public const int UniqueSymbols = 28;
    public const int Libraries = 15;
    public const int StubLibraries = 9;
    public const int RealLibraries = 6;
    public const int StubbedSymbols = 19;
    public const int RealLibrarySymbols = 7;
    public const int ReservedSymbols = 1;
    public const int InvalidSymbolNames = 1;
    public const int Collisions = 3;
    public const int Warnings = 14;
    public const int SpecialSymbols = 12;
    public const int StubLibraryCount = 9;
}
