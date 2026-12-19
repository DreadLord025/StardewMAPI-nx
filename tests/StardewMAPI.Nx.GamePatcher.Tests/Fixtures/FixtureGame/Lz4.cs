using System.Runtime.InteropServices;

namespace StardewValley.Network.Compress
{
    /// <summary>Synthetic mirror of StardewValley.Network.Compress.INetCompression.</summary>
    public interface INetCompression
    {
        byte[] CompressAbove(byte[] data, int threshold);

        byte[] DecompressBytes(byte[] data);

        bool TryDecompressStream(Stream stream, out byte[] result);
    }

    /// <summary>
    /// Synthetic mirror of StardewValley.Network.Compress.LZ4NetCompression: calls LWJGL.LZ4 (liblwjgl_lz4
    /// P/Invokes) and must only be executed after the disable-lz4-compression pass has stubbed it.
    /// </summary>
    public class LZ4NetCompression : INetCompression
    {
        public const int HeaderSize = 9;
        public static int CompressAboveCalls;
        public static int DecompressBytesCalls;
        public static int TryDecompressStreamCalls;

        public byte[] CompressAbove(byte[] data, int threshold)
        {
            CompressAboveCalls++;
            if (data.Length < threshold)
            {
                return data;
            }

            int bound = LWJGL.LZ4.CompressBound(data.Length);
            byte[] output = new byte[bound + HeaderSize];
            int written = LWJGL.LZ4.CompressDefault(data, IntPtr.Zero, 0, data.Length);
            if (written > 0)
            {
                output[0] = 127;
            }

            return output;
        }

        public byte[] DecompressBytes(byte[] data)
        {
            DecompressBytesCalls++;
            if (data.Length == 0 || data[0] != 127)
            {
                return data;
            }

            return DecompressImpl(data);
        }

        private static byte[] DecompressImpl(byte[] data)
        {
            int length = data.Length;
            byte[] output = new byte[length];
            LWJGL.LZ4.DecompressSafe(IntPtr.Zero, output, 0, data.Length);
            return output;
        }

        public bool TryDecompressStream(Stream stream, out byte[] result)
        {
            TryDecompressStreamCalls++;
            result = DecompressImpl(new byte[] { 127 });
            return true;
        }
    }

    /// <summary>Synthetic mirror of StardewValley.Network.Compress.NullNetCompression.</summary>
    public class NullNetCompression : INetCompression
    {
        public static int CompressAboveCalls;
        public static int DecompressBytesCalls;
        public static int TryDecompressStreamCalls;

        public byte[] CompressAbove(byte[] data, int threshold)
        {
            CompressAboveCalls++;
            return data;
        }

        public byte[] DecompressBytes(byte[] data)
        {
            DecompressBytesCalls++;
            return data;
        }

        public bool TryDecompressStream(Stream stream, out byte[] result)
        {
            TryDecompressStreamCalls++;
            result = null;
            return false;
        }
    }
}

namespace LWJGL
{
    /// <summary>Synthetic mirror of LWJGL.LZ4 with the three liblwjgl_lz4 P/Invoke declarations.</summary>
    public static class LZ4
    {
        public static int CompressBoundCalls;
        public static int CompressDefaultCalls;
        public static int DecompressSafeCalls;

        [DllImport("liblwjgl_lz4", EntryPoint = "Java_org_lwjgl_util_lz4_LZ4_LZ4_1compressBound", CallingConvention = CallingConvention.Cdecl)]
        private static extern int lwjgl_compressBound(IntPtr env, IntPtr obj, int inputSize);

        [DllImport("liblwjgl_lz4", EntryPoint = "Java_org_lwjgl_util_lz4_LZ4_nLZ4_1compress_1default", CallingConvention = CallingConvention.Cdecl)]
        private static extern int lwjgl_compress_default(IntPtr env, IntPtr obj, byte[] input, IntPtr output, int outputOffset, int inputSize);

        [DllImport("liblwjgl_lz4", EntryPoint = "Java_org_lwjgl_util_lz4_LZ4_nLZ4_1decompress_1safe", CallingConvention = CallingConvention.Cdecl)]
        private static extern int lwjgl_decompress_safe(IntPtr env, IntPtr obj, IntPtr input, byte[] output, int outputOffset, int inputSize);

        public static int CompressBound(int inputSize)
        {
            CompressBoundCalls++;
            return lwjgl_compressBound(IntPtr.Zero, IntPtr.Zero, inputSize);
        }

        public static int CompressDefault(byte[] input, IntPtr output, int outputOffset, int inputSize)
        {
            CompressDefaultCalls++;
            return lwjgl_compress_default(IntPtr.Zero, IntPtr.Zero, input, output, outputOffset, inputSize);
        }

        public static int DecompressSafe(IntPtr input, byte[] output, int outputOffset, int inputSize)
        {
            DecompressSafeCalls++;
            return lwjgl_decompress_safe(IntPtr.Zero, IntPtr.Zero, input, output, outputOffset, inputSize);
        }
    }
}
