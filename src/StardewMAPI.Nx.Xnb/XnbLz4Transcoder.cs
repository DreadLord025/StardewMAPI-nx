using System.Buffers.Binary;

namespace StardewMAPI.Nx.Xnb;

/// <summary>Outcome of transcoding one XNB container: the new bytes plus the compression before/after and payload size.</summary>
public sealed record XnbTranscodeResult(byte[] Bytes, XnbCompression InputCompression, XnbCompression OutputCompression, int PayloadSize);

/// <summary>
/// Offline build-time XNB transcoder: rewrites LZX- or LZ4-compressed XNB files as raw LZ4 block streams
/// (MonoGame flag 0x40), or as plain uncompressed XNB when the payload does not compress.
/// </summary>
/// <remarks>
/// Why: Stardew Valley's desktop XNB files are LZX compressed (flags 0x81). On the Switch the game decodes them
/// with MonoGame's managed <c>LzxDecoder</c>, which allocates a decoder (four Huffman tables) per asset and
/// inflates roughly 20x (measured on the 373 assets loaded for a save: 5.28 MB on disk -> 106 MB of payload).
/// MonoGame's <c>Lz4DecoderStream</c> decodes a raw LZ4 stream with a simple 64 KB window and no per-asset
/// decoder tables. Rewriting the files with this transcoder (host-side, at packaging time) removes the LZX work
/// from every load without any runtime change: <c>ContentManager.ReadAsset</c> already selects the decoder from
/// the header flags. The container layout is unchanged (same XNB header with flag 0x40, same reader table).
/// </remarks>
public static class XnbLz4Transcoder
{
    private const int MinMatch = 4;
    private const int LastLiterals = 5;
    private const int MaxOffset = 0xFFFF;
    private const int HashBits = 16;

    /// <summary>Largest decompressed payload MonoGame's runtime LZ4 XNB decoder (Lz4BlockDecoder) accepts.</summary>
    private const int MaxRuntimeLz4PayloadBytes = 64 * 1024 * 1024;

    /// <summary>
    /// Rewrites a compressed XNB as LZ4 (or uncompressed when LZ4 would be larger). An uncompressed input is
    /// returned unchanged. The output is deterministic; callers can compare <see cref="XnbTranscodeResult.Bytes"/>
    /// with the input to detect a change.
    /// </summary>
    public static Result<XnbTranscodeResult> ToLz4(byte[] fileBytes)
    {
        ArgumentNullException.ThrowIfNull(fileBytes);

        Result<XnbHeader> parsed = XnbHeader.Parse(fileBytes);
        if (parsed.IsFailure)
        {
            return Result<XnbTranscodeResult>.Fail(parsed.Error!);
        }

        XnbHeader header = parsed.Value;
        if (header.Compression == XnbCompression.None)
        {
            return Result<XnbTranscodeResult>.Ok(new XnbTranscodeResult(fileBytes, XnbCompression.None, XnbCompression.None, (int)header.DecompressedSize));
        }

        if (header.Compression == XnbCompression.Unknown)
        {
            return Result<XnbTranscodeResult>.Fail("Both LZX and LZ4 compression flags are set; refusing to transcode.");
        }

        if (header.DeclaredSize < (uint)header.HeaderSize || header.DeclaredSize > (uint)fileBytes.Length)
        {
            return Result<XnbTranscodeResult>.Fail($"Declared XNB size {header.DeclaredSize} is invalid for a {fileBytes.Length}-byte file.");
        }

        if (header.DecompressedSize > MaxRuntimeLz4PayloadBytes)
        {
            return Result<XnbTranscodeResult>.Fail(
                $"Declared decompressed size {header.DecompressedSize} exceeds the {MaxRuntimeLz4PayloadBytes}-byte runtime LZ4 payload limit; leaving the asset compressed as-is.");
        }

        int compressedSize = (int)header.DeclaredSize - header.HeaderSize;
        Result<byte[]> payloadResult = header.Compression == XnbCompression.Lzx
            ? XnbPayloadDecompressor.DecompressLzx(fileBytes, header.HeaderSize, compressedSize, (int)header.DecompressedSize)
            : XnbPayloadDecompressor.DecompressLz4(fileBytes, header.HeaderSize, compressedSize, (int)header.DecompressedSize);
        if (payloadResult.IsFailure)
        {
            return Result<XnbTranscodeResult>.Fail(payloadResult.Error!);
        }

        byte[] payload = payloadResult.Value;
        byte[] lz4 = CompressLz4(payload);
        byte flagsWithoutCompression = (byte)(header.Flags & ~(XnbFormat.FlagLzx | XnbFormat.FlagLz4));
        byte[] output;

        if (lz4.Length >= payload.Length)
        {
            // Incompressible payload: store it uncompressed (still removes the LZX decode).
            output = new byte[XnbFormat.MinimumHeaderSize + payload.Length];
            fileBytes.AsSpan(0, 5).CopyTo(output);
            output[5] = flagsWithoutCompression;
            BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(6, 4), (uint)output.Length);
            payload.CopyTo(output, XnbFormat.MinimumHeaderSize);
            return Result<XnbTranscodeResult>.Ok(new XnbTranscodeResult(output, header.Compression, XnbCompression.None, payload.Length));
        }

        output = new byte[XnbFormat.CompressedHeaderSize + lz4.Length];
        fileBytes.AsSpan(0, 5).CopyTo(output);
        output[5] = (byte)(flagsWithoutCompression | XnbFormat.FlagLz4);
        BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(6, 4), (uint)output.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(10, 4), (uint)payload.Length);
        lz4.CopyTo(output, XnbFormat.CompressedHeaderSize);
        return Result<XnbTranscodeResult>.Ok(new XnbTranscodeResult(output, header.Compression, XnbCompression.Lz4, payload.Length));
    }

    /// <summary>
    /// Compresses <paramref name="src"/> as one raw LZ4 block (the format MonoGame's <c>Lz4DecoderStream</c>
    /// reads: token/literals/16-bit offset/match, max offset 65535, last 5 bytes literals, last match starts at
    /// least 12 bytes before the end).
    /// </summary>
    internal static byte[] CompressLz4(ReadOnlySpan<byte> src)
    {
        int n = src.Length;
        byte[] dst = new byte[n + (n / 255) + 32];
        int dp = 0;

        if (n >= 13)
        {
            int[] table = new int[1 << HashBits];
            Array.Fill(table, -1);
            int anchor = 0;
            int ip = 0;
            int matchFindLimit = n - 12;
            int matchEndLimit = n - LastLiterals;

            while (ip < matchFindLimit)
            {
                uint value = BinaryPrimitives.ReadUInt32LittleEndian(src.Slice(ip, 4));
                int hash = (int)((value * 2654435761u) >> (32 - HashBits));
                int reference = table[hash];
                table[hash] = ip;

                if (reference < 0
                    || ip - reference > MaxOffset
                    || BinaryPrimitives.ReadUInt32LittleEndian(src.Slice(reference, 4)) != value)
                {
                    ip++;
                    continue;
                }

                int matchLength = MinMatch;
                while (ip + matchLength < matchEndLimit && src[reference + matchLength] == src[ip + matchLength])
                {
                    matchLength++;
                }

                int literalLength = ip - anchor;
                int matchCode = matchLength - MinMatch;
                dst[dp++] = (byte)(((literalLength >= 15 ? 15 : literalLength) << 4) | (matchCode >= 15 ? 15 : matchCode));
                if (literalLength >= 15)
                {
                    int remaining = literalLength - 15;
                    while (remaining >= 255)
                    {
                        dst[dp++] = 255;
                        remaining -= 255;
                    }

                    dst[dp++] = (byte)remaining;
                }

                src.Slice(anchor, literalLength).CopyTo(dst.AsSpan(dp));
                dp += literalLength;

                int offset = ip - reference;
                dst[dp++] = (byte)(offset & 0xFF);
                dst[dp++] = (byte)((offset >> 8) & 0xFF);

                if (matchCode >= 15)
                {
                    int remaining = matchCode - 15;
                    while (remaining >= 255)
                    {
                        dst[dp++] = 255;
                        remaining -= 255;
                    }

                    dst[dp++] = (byte)remaining;
                }

                ip += matchLength;
                anchor = ip;
            }

            dp = EmitLastLiterals(src, dst, dp, anchor, n);
        }
        else
        {
            dp = EmitLastLiterals(src, dst, dp, 0, n);
        }

        return dst.AsSpan(0, dp).ToArray();
    }

    private static int EmitLastLiterals(ReadOnlySpan<byte> src, byte[] dst, int dp, int anchor, int end)
    {
        int literalLength = end - anchor;
        dst[dp++] = (byte)((literalLength >= 15 ? 15 : literalLength) << 4);
        if (literalLength >= 15)
        {
            int remaining = literalLength - 15;
            while (remaining >= 255)
            {
                dst[dp++] = 255;
                remaining -= 255;
            }

            dst[dp++] = (byte)remaining;
        }

        src.Slice(anchor, literalLength).CopyTo(dst.AsSpan(dp));
        return dp + literalLength;
    }
}
