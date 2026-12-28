#nullable enable
// Container codec for the port's internal save format (generated typed JSON, optionally zlib-compressed).
// Compiled into the generated SaveSerialization helper assembly.
using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;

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
            byte[] payload = compress ? CompressJson(json) : json;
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
                byte[] payload;
                if ((flags & FlagZlib) != 0)
                {
                    payload = DecompressJson(data, 5, data.Length - 5);
                }
                else
                {
                    payload = new byte[data.Length - 5];
                    Buffer.BlockCopy(data, 5, payload, 0, payload.Length);
                }

                var reader = new JsonIn(payload, 0, payload.Length);
                // Run the game's SerializableDictionary<,> static constructors (SaveSerializer.GetSerializer is not
                // thread-safe) on this thread before SaveJsonParallel starts its helper threads.
                Generated.SaveJsonGenerated.WarmupForParallel();
                StardewValley.SaveGame? save = Generated.SaveJsonGenerated.Read(reader);
                ResetCachedDisplayNames(save);
                return save ?? throw new SaveJsonFormatException("Save JSON has no root object.");
            }

            // Legacy path: plain XML or already-inflated zlib XML (vanilla reader, unchanged).
            StardewValley.SaveGame legacy = StardewValley.SaveSerialization.SaveSerializer.Deserialize<StardewValley.SaveGame>(new MemoryStream(data, writable: false));
            ResetCachedDisplayNames(legacy);
            return legacy;
        }

        // Native zlib bridge (src/native/zlib_bridge.c, linked into the Switch launcher): avoids the managed
        // Ionic.Zlib stream for the SJ01 payload. On non-Switch hosts the symbols are absent and the code
        // falls back to Ionic.Zlib (which remains referenced in Stardew Valley.dll).
        private static int s_NativeZlibState; // 0 untried, 1 available, -1 unavailable

        [DllImport("mgruntime", EntryPoint = "stmapi_zlib_compress", CallingConvention = CallingConvention.Cdecl)]
        private static extern int NativeZlibCompress(IntPtr source, UIntPtr sourceLength, out IntPtr output, out UIntPtr outputLength);

        [DllImport("mgruntime", EntryPoint = "stmapi_zlib_decompress", CallingConvention = CallingConvention.Cdecl)]
        private static extern int NativeZlibDecompress(IntPtr source, UIntPtr sourceLength, out IntPtr output, out UIntPtr outputLength);

        [DllImport("mgruntime", EntryPoint = "stmapi_zlib_free", CallingConvention = CallingConvention.Cdecl)]
        private static extern void NativeZlibFree(IntPtr buffer);

        private static byte[] CompressJson(byte[] json)
        {
            if (TryNativeZlib(json, 0, json.Length, compress: true, out byte[]? compressed))
            {
                return compressed!;
            }

            return Ionic.Zlib.ZlibStream.CompressBuffer(json);
        }

        private static byte[] DecompressJson(byte[] container, int offset, int length)
        {
            if (TryNativeZlib(container, offset, length, compress: false, out byte[]? decompressed))
            {
                return decompressed!;
            }

            byte[] payload = new byte[length];
            Buffer.BlockCopy(container, offset, payload, 0, length);
            return Ionic.Zlib.ZlibStream.UncompressBuffer(payload);
        }

        private static bool TryNativeZlib(byte[] data, int offset, int length, bool compress, out byte[]? result)
        {
            result = null;
            if (Volatile.Read(ref s_NativeZlibState) < 0 || length <= 0 || offset < 0 || offset > data.Length - length)
            {
                return false;
            }

            GCHandle pin = default;
            IntPtr buffer = IntPtr.Zero;
            try
            {
                pin = GCHandle.Alloc(data, GCHandleType.Pinned);
                IntPtr source = IntPtr.Add(pin.AddrOfPinnedObject(), offset);
                UIntPtr outputLength;
                int status;
                if (compress)
                {
                    status = NativeZlibCompress(source, (UIntPtr)length, out buffer, out outputLength);
                }
                else
                {
                    status = NativeZlibDecompress(source, (UIntPtr)length, out buffer, out outputLength);
                }

                if (status == 0 || buffer == IntPtr.Zero)
                {
                    return false;
                }

                if (outputLength.ToUInt64() > int.MaxValue)
                {
                    return false;
                }

                byte[] bytes = GC.AllocateUninitializedArray<byte>((int)outputLength.ToUInt64());
                if (bytes.Length != 0)
                {
                    Marshal.Copy(buffer, bytes, 0, bytes.Length);
                }

                Volatile.Write(ref s_NativeZlibState, 1);
                result = bytes;
                return true;
            }
            catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
            {
                Volatile.Write(ref s_NativeZlibState, -1);
                return false;
            }
            finally
            {
                if (buffer != IntPtr.Zero)
                {
                    NativeZlibFree(buffer);
                }

                if (pin.IsAllocated)
                {
                    pin.Free();
                }
            }
        }

        /// <summary>
        /// Resets the cached <c>Character.displayName</c> of every loaded character (farmer, farmhands, location NPCs,
        /// pets, horses, children and farm animals) so the next read recomputes it from <c>name.Value</c> via the
        /// virtual <c>translateName()</c>.
        /// Both readers replace the readonly <c>NetString name</c> field with a fresh instance (XmlSerializer treats
        /// <c>NetString</c> as a collection and materializes a new one; the generated JSON reader creates new
        /// wrappers), so the <c>name.fieldChangeVisibleEvent</c> handler that calls <c>resetCachedDisplayName()</c>
        /// (<c>Pet.initNetFields</c>) never fires. Characters whose constructors pre-set the cache (e.g. the
        /// parameterless <c>Pet()</c> ctor runs <c>displayName = name.Value</c> while <c>name</c> is the default
        /// <c>"Dog"</c>, and <c>Pet/Horse/Child.reloadData()</c> are empty so nothing clears it later) would otherwise
        /// keep the stale constructor name ("Dog") even though <c>name</c>/<c>petType</c> loaded correctly.
        /// </summary>
        private static void ResetCachedDisplayNames(StardewValley.SaveGame? save)
        {
            if (save is null)
            {
                return;
            }

            ResetCharacterDisplayName(save.player);
            if (save.farmhands is not null)
            {
                foreach (StardewValley.Farmer farmer in save.farmhands)
                {
                    ResetCharacterDisplayName(farmer);
                }
            }

            if (save.locations is null)
            {
                return;
            }

            foreach (StardewValley.GameLocation? location in save.locations)
            {
                if (location is null)
                {
                    continue;
                }

                if (location.characters is not null)
                {
                    foreach (StardewValley.NPC npc in location.characters)
                    {
                        ResetCharacterDisplayName(npc);
                    }
                }

                if (location.animals is not null)
                {
                    foreach (var batch in location.animals)
                    {
                        foreach (var pair in batch)
                        {
                            ResetCharacterDisplayName(pair.Value);
                        }
                    }
                }
            }
        }

        private static void ResetCharacterDisplayName(StardewValley.Character? character)
        {
            if (character is not null)
            {
                character.displayName = null!;
            }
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
