#nullable enable
// Container codec for the port's internal save format (generated typed JSON, optionally zlib-compressed).
// Compiled into the generated SaveSerialization helper assembly.
using System;
using System.IO;

namespace StardewMAPI.Nx.SaveSerialization
{
    /// <summary>
    /// Serializes/deserializes the main <c>SaveGame</c> object using the generated typed JSON serializer.
    /// Container: 4-byte magic <c>"SJ01"</c>, 1 flags byte (bit 0 = zlib-compressed payload), payload.
    /// Legacy plain-XML and zlib-XML (already inflated by <c>SaveGame.TryReadSaveFile</c> or raw <c>0x78</c>) saves are
    /// detected and delegated to the untouched vanilla XML reader.
    /// </summary>
    public static class SaveJsonCodec
    {
        public const byte FormatVersion = 1;
        public const byte FlagZlib = 1;

        /// <summary>Gets a value indicating whether <paramref name="data"/> starts with the JSON-save magic.</summary>
        public static bool IsJsonSave(ReadOnlySpan<byte> data) =>
            data.Length >= 5 && data[0] == (byte)'S' && data[1] == (byte)'J' && data[2] == (byte)'0' && data[3] == (byte)'1';

        /// <summary>Serializes a SaveGame to the container bytes (JSON + optional zlib).</summary>
        public static byte[] Serialize(StardewValley.SaveGame save, bool compress = true)
        {
            if (save is null)
            {
                throw new ArgumentNullException(nameof(save));
            }

            var writer = new JsonOut(1 << 21);
            Generated.SaveJsonGenerated.Write(writer, save);
            byte[] json = writer.ToArray();
            byte[] payload = compress ? Ionic.Zlib.ZlibStream.CompressBuffer(json) : json;
            var output = new byte[5 + payload.Length];
            output[0] = (byte)'S';
            output[1] = (byte)'J';
            output[2] = (byte)'0';
            output[3] = (byte)'1';
            output[4] = compress ? FlagZlib : (byte)0;
            Buffer.BlockCopy(payload, 0, output, 5, payload.Length);
            return output;
        }

        /// <summary>Deserializes a JSON-save container or a legacy XML save into a SaveGame.</summary>
        public static StardewValley.SaveGame Deserialize(byte[] data)
        {
            if (data is null)
            {
                throw new ArgumentNullException(nameof(data));
            }

            if (IsJsonSave(data))
            {
                byte flags = data[4];
                byte[] payload = new byte[data.Length - 5];
                Buffer.BlockCopy(data, 5, payload, 0, payload.Length);
                if ((flags & FlagZlib) != 0)
                {
                    payload = Ionic.Zlib.ZlibStream.UncompressBuffer(payload);
                }

                var reader = new JsonIn(payload, 0, payload.Length);
                // Run the game's SerializableDictionary<,> static constructors (SaveSerializer.GetSerializer is not
                // thread-safe) on this thread before SaveJsonParallel starts its helper threads.
                Generated.SaveJsonGenerated.WarmupForParallel();
                StardewValley.SaveGame? save = Generated.SaveJsonGenerated.Read(reader);
                return save ?? throw new SaveJsonFormatException("Save JSON has no root object.");
            }

            // Legacy path: plain XML or already-inflated zlib XML (vanilla reader, unchanged).
            return StardewValley.SaveSerialization.SaveSerializer.Deserialize<StardewValley.SaveGame>(new MemoryStream(data, writable: false));
        }

        /// <summary>Reads the whole stream and deserializes it (JSON container or legacy XML/zlib).</summary>
        public static StardewValley.SaveGame Deserialize(Stream stream)
        {
            if (stream is null)
            {
                throw new ArgumentNullException(nameof(stream));
            }

            using var ms = new MemoryStream();
            stream.CopyTo(ms);
            return Deserialize(ms.ToArray());
        }

        /// <summary>Writes a SaveGame to <paramref name="target"/> in the JSON container format.</summary>
        public static void Write(Stream target, StardewValley.SaveGame save)
        {
            byte[] bytes = Serialize(save, compress: true);
            target.Write(bytes, 0, bytes.Length);
        }
    }
}
