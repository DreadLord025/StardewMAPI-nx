using System.Buffers.Binary;
using System.Text;

namespace StardewMAPI.Nx.Xnb.Tests;

/// <summary>
/// Builds synthetic XNB byte streams for tests. No game content is embedded: LZX fixtures use
/// valid "uncompressed" LZX blocks and LZ4 fixtures use handcrafted raw LZ4 blocks.
/// </summary>
internal static class SyntheticXnb
{
    public const string XnaTexture2DReader =
        "Microsoft.Xna.Framework.Content.Texture2DReader, Microsoft.Xna.Framework.Graphics, Version=4.0.0.0, Culture=neutral, PublicKeyToken=842cf8be1de50553";

    public const string XnaSpriteFontReader =
        "Microsoft.Xna.Framework.Content.SpriteFontReader, Microsoft.Xna.Framework.Graphics, Version=4.0.0.0, Culture=neutral, PublicKeyToken=842cf8be1de50553";

    public const string XnaStringReader =
        "Microsoft.Xna.Framework.Content.StringReader, Microsoft.Xna.Framework.Graphics, Version=4.0.0.0, Culture=neutral, PublicKeyToken=842cf8be1de50553";

    public const string MonoGame380EffectReader =
        "Microsoft.Xna.Framework.Content.EffectReader, MonoGame.Framework, Version=3.8.0.1641, Culture=neutral, PublicKeyToken=null";

    public const string MonoGame3861EffectReader =
        "Microsoft.Xna.Framework.Content.EffectReader, MonoGame.Framework, Version=3.8.3.1, Culture=neutral, PublicKeyToken=null";

    public const string XnaEffectReader =
        "Microsoft.Xna.Framework.Content.EffectReader, Microsoft.Xna.Framework.Graphics, Version=4.0.0.0, Culture=neutral, PublicKeyToken=842cf8be1de50553";

    public const string XnaListOfStringReader =
        "Microsoft.Xna.Framework.Content.ListReader`1[[System.String, mscorlib, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089]]";

    public static byte[] BuildUncompressedXnb(
        string primaryReader,
        byte[] primaryData,
        byte platform = (byte)'w',
        byte version = 5,
        byte flags = 0x01,
        string[]? additionalReaders = null,
        int readerVersion = 0,
        int sharedResources = 0)
    {
        byte[] payload = BuildPayload(primaryReader, primaryData, additionalReaders, readerVersion, sharedResources);
        return BuildFile(platform, version, flags, payload);
    }

    public static byte[] BuildPayload(
        string primaryReader,
        byte[] primaryData,
        string[]? additionalReaders = null,
        int readerVersion = 0,
        int sharedResources = 0)
    {
        var readers = new List<string> { primaryReader };
        if (additionalReaders is not null)
        {
            readers.AddRange(additionalReaders);
        }

        using var ms = new MemoryStream();
        Write7BitEncodedInt(ms, readers.Count);
        foreach (string reader in readers)
        {
            WriteString(ms, reader);
            WriteInt32(ms, readerVersion);
        }

        Write7BitEncodedInt(ms, sharedResources);
        Write7BitEncodedInt(ms, 1); // primary reader index (1-based)
        ms.Write(primaryData, 0, primaryData.Length);
        return ms.ToArray();
    }

    public static byte[] BuildFile(byte platform, byte version, byte flags, byte[] payload)
    {
        if ((flags & (0x80 | 0x40)) != 0)
        {
            throw new ArgumentException("Use BuildLzxXnb or BuildLz4Xnb for compressed XNB fixtures.", nameof(flags));
        }

        int headerSize = XnbFormat.MinimumHeaderSize;
        int declaredSize = headerSize + payload.Length;

        using var ms = new MemoryStream();
        ms.WriteByte((byte)'X');
        ms.WriteByte((byte)'N');
        ms.WriteByte((byte)'B');
        ms.WriteByte(platform);
        ms.WriteByte(version);
        ms.WriteByte(flags);
        WriteUInt32(ms, (uint)declaredSize);
        ms.Write(payload, 0, payload.Length);
        return ms.ToArray();
    }

    public static byte[] BuildLzxXnb(byte[] payload, string primaryReader = XnaStringReader, byte[]? primaryData = null, byte platform = (byte)'w', byte flags = 0x81, int intelFilesize = 0)
    {
        _ = primaryData;
        byte[] compressed = BuildLzxCompressedPayload(payload, intelFilesize);
        int declaredSize = 14 + compressed.Length;
        using var ms = new MemoryStream();
        ms.WriteByte((byte)'X');
        ms.WriteByte((byte)'N');
        ms.WriteByte((byte)'B');
        ms.WriteByte(platform);
        ms.WriteByte(5);
        ms.WriteByte(flags);
        WriteUInt32(ms, (uint)declaredSize);
        WriteUInt32(ms, (uint)payload.Length);
        ms.Write(compressed, 0, compressed.Length);
        _ = primaryReader;
        return ms.ToArray();
    }

    public static byte[] BuildLz4Xnb(byte[] payload, byte platform = (byte)'S', byte flags = 0x41)
    {
        byte[] compressed = BuildLz4LiteralOnlyBlock(payload);
        int declaredSize = 14 + compressed.Length;
        using var ms = new MemoryStream();
        ms.WriteByte((byte)'X');
        ms.WriteByte((byte)'N');
        ms.WriteByte((byte)'B');
        ms.WriteByte(platform);
        ms.WriteByte(5);
        ms.WriteByte(flags);
        WriteUInt32(ms, (uint)declaredSize);
        WriteUInt32(ms, (uint)payload.Length);
        ms.Write(compressed, 0, compressed.Length);
        return ms.ToArray();
    }

    /// <summary>
    /// Wraps <paramref name="payload"/> in valid XNB LZX chunk framing: each chunk holds one LZX
    /// "uncompressed" block (R0=R1=R2=1) inside the native 2-byte / 0xFF frame header the MonoGame
    /// LzxDecoderStream reads. Chunk output size is 32 KiB for full chunks; the final (or short)
    /// chunk uses the 0xFF frame-size form.
    /// </summary>
    public static byte[] BuildLzxCompressedPayload(byte[] payload, int intelFilesize = 0)
    {
        const int frameSize = 0x8000;
        using var output = new MemoryStream();
        int pos = 0;
        bool firstBlock = true;
        Span<byte> r = stackalloc byte[4];
        while (pos < payload.Length)
        {
            int length = Math.Min(frameSize, payload.Length - pos);
            using var block = new MemoryStream();

            if (firstBlock && intelFilesize != 0)
            {
                // Stream header: 1-bit intel flag, 32-bit intel filesize (16+16), then block header (3-bit type,
                // 24-bit length) padded to 64 bits. Uncompressed blocks follow the header with R0/R1/R2.
                ulong header64 = (1UL << 63)
                    | ((ulong)((uint)intelFilesize >> 16) << 47)
                    | ((ulong)((uint)intelFilesize & 0xFFFF) << 31)
                    | (3UL << 28)
                    | ((ulong)length << 4);
                for (int word = 0; word < 4; word++)
                {
                    ushort w = (ushort)(header64 >> (48 - (16 * word)));
                    block.WriteByte((byte)(w & 0xFF));
                    block.WriteByte((byte)(w >> 8));
                }
            }
            else
            {
                // 24-bit block size is written as 16 bits MSB-first followed by 8 bits; the bitstream
                // loads 16-bit little-endian words and consumes them MSB-first.
                uint headerBits = firstBlock
                    ? (0u << 31) | (3u << 28) | ((uint)length << 4)
                    : (3u << 29) | ((uint)length << 5);
                ushort word1 = (ushort)(headerBits >> 16);
                ushort word2 = (ushort)(headerBits & 0xFFFF);
                block.WriteByte((byte)(word1 & 0xFF));
                block.WriteByte((byte)(word1 >> 8));
                block.WriteByte((byte)(word2 & 0xFF));
                block.WriteByte((byte)(word2 >> 8));
            }

            // Uncompressed blocks carry R0/R1/R2 as little-endian uint32 values.
            BinaryPrimitives.WriteUInt32LittleEndian(r, 1);
            for (int i = 0; i < 3; i++)
            {
                block.Write(r);
            }

            block.Write(payload, pos, length);
            if ((length & 1) == 1)
            {
                block.WriteByte(0);
            }

            byte[] blockBytes = block.ToArray();
            bool defaultFrame = length == frameSize;
            if (defaultFrame)
            {
                output.WriteByte((byte)(blockBytes.Length >> 8));
                output.WriteByte((byte)(blockBytes.Length & 0xFF));
            }
            else
            {
                output.WriteByte(0xFF);
                output.WriteByte((byte)(length >> 8));
                output.WriteByte((byte)(length & 0xFF));
                output.WriteByte((byte)(blockBytes.Length >> 8));
                output.WriteByte((byte)(blockBytes.Length & 0xFF));
            }

            output.Write(blockBytes, 0, blockBytes.Length);
            pos += length;
            firstBlock = false;
        }

        return output.ToArray();
    }

    /// <summary>Encodes a raw LZ4 block containing only literals (a valid final LZ4 sequence).</summary>
    public static byte[] BuildLz4LiteralOnlyBlock(byte[] payload)
    {
        using var ms = new MemoryStream();
        if (payload.Length < 15)
        {
            ms.WriteByte((byte)(payload.Length << 4));
        }
        else
        {
            ms.WriteByte(0xF0);
            int remaining = payload.Length - 15;
            while (remaining >= 255)
            {
                ms.WriteByte(255);
                remaining -= 255;
            }

            ms.WriteByte((byte)remaining);
        }

        ms.Write(payload, 0, payload.Length);
        return ms.ToArray();
    }

    public static byte[] StringData(string value)
    {
        using var ms = new MemoryStream();
        WriteString(ms, value);
        return ms.ToArray();
    }

    public static byte[] TextureData(int surfaceFormat, int width, int height, int levelCount, byte[] pixels)
    {
        using var ms = new MemoryStream();
        WriteInt32(ms, surfaceFormat);
        WriteInt32(ms, width);
        WriteInt32(ms, height);
        WriteInt32(ms, levelCount);
        WriteInt32(ms, pixels.Length);
        ms.Write(pixels, 0, pixels.Length);
        return ms.ToArray();
    }

    public static byte[] TextureData(int surfaceFormat, int width, int height, int levelCount, int bytesPerLevel = 4)
    {
        using var ms = new MemoryStream();
        WriteInt32(ms, surfaceFormat);
        WriteInt32(ms, width);
        WriteInt32(ms, height);
        WriteInt32(ms, levelCount);
        for (int level = 0; level < levelCount; level++)
        {
            WriteInt32(ms, bytesPerLevel);
            ms.Write(new byte[bytesPerLevel], 0, bytesPerLevel);
        }

        return ms.ToArray();
    }

    public static byte[] EffectData(int mgfxVersion, int profileId, int effectKey, byte[]? body = null)
    {
        using var ms = new MemoryStream();
        ms.Write(Encoding.ASCII.GetBytes("MGFX"), 0, 4);
        ms.WriteByte((byte)mgfxVersion);
        ms.WriteByte((byte)profileId);
        WriteInt32(ms, effectKey);
        if (body is not null)
        {
            ms.Write(body, 0, body.Length);
        }

        byte[] mgfx = ms.ToArray();
        using var payload = new MemoryStream();
        WriteInt32(payload, mgfx.Length);
        payload.Write(mgfx, 0, mgfx.Length);
        return payload.ToArray();
    }

    public static byte[] EffectDataWithRawBytes(byte[] rawMgfxBytes)
    {
        using var payload = new MemoryStream();
        WriteInt32(payload, rawMgfxBytes.Length);
        payload.Write(rawMgfxBytes, 0, rawMgfxBytes.Length);
        return payload.ToArray();
    }

    public static void Write7BitEncodedInt(Stream stream, int value)
    {
        uint v = (uint)value;
        while (v >= 0x80)
        {
            stream.WriteByte((byte)(v | 0x80));
            v >>= 7;
        }

        stream.WriteByte((byte)v);
    }

    public static void WriteString(Stream stream, string value)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(value);
        Write7BitEncodedInt(stream, bytes.Length);
        stream.Write(bytes, 0, bytes.Length);
    }

    public static void WriteInt32(Stream stream, int value)
    {
        Span<byte> buffer = stackalloc byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(buffer, value);
        stream.Write(buffer);
    }

    public static void WriteUInt32(Stream stream, uint value)
    {
        Span<byte> buffer = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(buffer, value);
        stream.Write(buffer);
    }
}
