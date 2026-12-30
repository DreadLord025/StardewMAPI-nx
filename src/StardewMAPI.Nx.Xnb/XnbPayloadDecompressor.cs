using System.Buffers.Binary;

namespace StardewMAPI.Nx.Xnb;

/// <summary>
/// Decompresses XNB payloads. The LZX chunk framing mirrors MonoGame's <c>LzxDecoderStream</c>
/// (2-byte big-endian block size per chunk, 32 KiB output chunks unless a 0xFF prefix overrides the
/// frame size) and the LZ4 path decodes MonoGame's raw LZ4 block stream.
/// </summary>
internal static class XnbPayloadDecompressor
{
    private const int DefaultFrameSize = 0x8000;

    /// <summary>Upper bound for a decompressed payload accepted by the offline XNB tooling (512 MiB).</summary>
    internal const int MaxDecompressedSize = 512 * 1024 * 1024;

    /// <summary>Decompresses an LZX payload slice using the XNB chunk framing.</summary>
    public static Result<byte[]> DecompressLzx(byte[] fileBytes, int payloadOffset, int compressedSize, int decompressedSize)
    {
        if (decompressedSize < 0)
        {
            return Result<byte[]>.Fail("Declared decompressed size is negative.");
        }

        if (decompressedSize > MaxDecompressedSize)
        {
            return Result<byte[]>.Fail($"Declared decompressed size {decompressedSize} exceeds the {MaxDecompressedSize}-byte limit.");
        }

        if (compressedSize < 0 || payloadOffset < 0 || payloadOffset + compressedSize > fileBytes.Length)
        {
            return Result<byte[]>.Fail("Compressed XNB payload extends past the end of the file.");
        }

        var decoder = new LzxDecoder(16);
        // Do not reserve the declared capacity up front: a tiny corrupt payload can declare hundreds of MiB.
        using var output = new MemoryStream(Math.Min(decompressedSize, 64 * 1024));
        using var stream = new MemoryStream(fileBytes, payloadOffset, compressedSize, writable: false);

        long pos = 0;
        while (pos < compressedSize)
        {
            long chunkOffset = pos;
            int hi = stream.ReadByte();
            int lo = stream.ReadByte();
            if (hi < 0 || lo < 0)
            {
                return Result<byte[]>.Fail("Truncated LZX chunk header.");
            }

            int blockSize = (hi << 8) | lo;
            int frameSize = DefaultFrameSize;
            if (hi == 0xFF)
            {
                hi = lo;
                lo = stream.ReadByte();
                if (lo < 0)
                {
                    return Result<byte[]>.Fail("Truncated LZX chunk frame-size header.");
                }

                frameSize = (hi << 8) | lo;
                hi = stream.ReadByte();
                lo = stream.ReadByte();
                if (hi < 0 || lo < 0)
                {
                    return Result<byte[]>.Fail("Truncated LZX chunk block-size header.");
                }

                blockSize = (hi << 8) | lo;
                pos += 5;
            }
            else
            {
                pos += 2;
            }

            if (blockSize == 0 || frameSize == 0)
            {
                break;
            }

            if (frameSize > DefaultFrameSize)
            {
                return Result<byte[]>.Fail($"LZX chunk frame size {frameSize} at offset {chunkOffset} exceeds the {DefaultFrameSize}-byte window.");
            }

            if ((long)output.Length + frameSize > decompressedSize)
            {
                return Result<byte[]>.Fail($"LZX chunk output {output.Length + (long)frameSize} at offset {chunkOffset} exceeds the declared decompressed size {decompressedSize}.");
            }

            if (pos + blockSize > compressedSize)
            {
                return Result<byte[]>.Fail($"LZX chunk block size {blockSize} at offset {chunkOffset} exceeds the compressed payload.");
            }

            int rc;
            try
            {
                rc = decoder.Decompress(stream, blockSize, output, frameSize);
            }
            catch (Exception ex) when (ex is IOException or ArgumentException or OverflowException or IndexOutOfRangeException or InvalidOperationException)
            {
                return Result<byte[]>.Fail($"LZX block decompression failed ({ex.GetType().Name}: {ex.Message}) at compressed offset {pos}.");
            }

            if (rc != 0)
            {
                return Result<byte[]>.Fail($"LZX block decompression failed (rc={rc}) at compressed offset {pos}.");
            }

            pos += blockSize;
            stream.Seek(pos, SeekOrigin.Begin);
        }

        if (output.Length != decompressedSize)
        {
            return Result<byte[]>.Fail($"LZX decompressed {output.Length} bytes but the header declares {decompressedSize}.");
        }

        return Result<byte[]>.Ok(output.ToArray());
    }

    /// <summary>Decompresses a raw LZ4 block stream as used by MonoGame's Lz4DecoderStream.</summary>
    public static Result<byte[]> DecompressLz4(byte[] fileBytes, int payloadOffset, int length, int decompressedSize)
    {
        if (decompressedSize < 0)
        {
            return Result<byte[]>.Fail("Declared decompressed size is negative.");
        }

        if (decompressedSize > MaxDecompressedSize)
        {
            return Result<byte[]>.Fail($"Declared decompressed size {decompressedSize} exceeds the {MaxDecompressedSize}-byte limit.");
        }

        if (length < 0 || payloadOffset < 0 || payloadOffset + length > fileBytes.Length)
        {
            return Result<byte[]>.Fail("Compressed XNB payload extends past the end of the file.");
        }

        // LZ4 can emit at most ~255 output bytes per compressed byte (a 0xFF extension byte adds 255 to a
        // match run); reject declared sizes that the compressed payload can never produce before allocating.
        if (decompressedSize > ((long)length * 255) + 16)
        {
            return Result<byte[]>.Fail($"Declared LZ4 decompressed size {decompressedSize} cannot be produced by the {length}-byte compressed payload.");
        }

        byte[] output = new byte[decompressedSize];
        int inPos = payloadOffset;
        int inEnd = payloadOffset + length;
        int outPos = 0;

        while (inPos < inEnd)
        {
            int token = fileBytes[inPos++];

            long literalLength = token >> 4;
            if (literalLength == 15)
            {
                int b;
                do
                {
                    if (inPos >= inEnd)
                    {
                        return Result<byte[]>.Fail("Truncated LZ4 literal length.");
                    }

                    b = fileBytes[inPos++];
                    literalLength += b;
                    if (literalLength > decompressedSize - (long)outPos)
                    {
                        return Result<byte[]>.Fail("LZ4 literal run overflows the declared decompressed size.");
                    }
                }
                while (b == 255);
            }

            if ((long)inPos + literalLength > inEnd)
            {
                return Result<byte[]>.Fail("LZ4 literal run extends past the compressed payload.");
            }

            if (literalLength > decompressedSize - (long)outPos)
            {
                return Result<byte[]>.Fail("LZ4 literal run overflows the declared decompressed size.");
            }

            int literalCount = (int)literalLength;
            if (literalCount > 0)
            {
                Buffer.BlockCopy(fileBytes, inPos, output, outPos, literalCount);
            }

            inPos += literalCount;
            outPos += literalCount;

            if (inPos >= inEnd)
            {
                break;
            }

            if (inPos + 2 > inEnd)
            {
                return Result<byte[]>.Fail("Truncated LZ4 match offset.");
            }

            int matchOffset = BinaryPrimitives.ReadUInt16LittleEndian(fileBytes.AsSpan(inPos, 2));
            inPos += 2;
            if (matchOffset == 0 || matchOffset > outPos)
            {
                return Result<byte[]>.Fail($"Invalid LZ4 match offset {matchOffset} at output position {outPos}.");
            }

            long matchLength = token & 0x0F;
            if (matchLength == 15)
            {
                int b;
                do
                {
                    if (inPos >= inEnd)
                    {
                        return Result<byte[]>.Fail("Truncated LZ4 match length.");
                    }

                    b = fileBytes[inPos++];
                    matchLength += b;
                    if (matchLength + 4 > decompressedSize - (long)outPos)
                    {
                        return Result<byte[]>.Fail("LZ4 match run overflows the declared decompressed size.");
                    }
                }
                while (b == 255);
            }

            matchLength += 4;
            if (matchLength > decompressedSize - (long)outPos)
            {
                return Result<byte[]>.Fail("LZ4 match run overflows the declared decompressed size.");
            }

            int matchCount = (int)matchLength;
            int srcPos = outPos - matchOffset;
            for (int k = 0; k < matchCount; k++)
            {
                output[outPos++] = output[srcPos++];
            }
        }

        if (outPos != decompressedSize)
        {
            return Result<byte[]>.Fail($"LZ4 decompressed {outPos} bytes but the header declares {decompressedSize}.");
        }

        return Result<byte[]>.Ok(output);
    }
}
