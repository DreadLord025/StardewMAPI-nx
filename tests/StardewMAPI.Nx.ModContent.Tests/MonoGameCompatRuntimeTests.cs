using System.Collections;
using System.Reflection;
using Xunit;

namespace StardewMAPI.Nx.ModContent.Tests;

/// <summary>
/// Regression tests for the managed MonoGame compat runtime fixes (applied by
/// native/monogame-compat/patches/monogame-runtime-fixes.patch). They exercise the built assembly through
/// reflection because these types are internal to MonoGame.Framework.dll.
/// </summary>
public sealed class MonoGameCompatRuntimeTests
{
    private const string MonoGameAssembly = "MonoGame.Framework";

    private static Type? RuntimeType(string fullName)
    {
        return Type.GetType(fullName + ", " + MonoGameAssembly);
    }

    [Fact]
    public void Lz4BlockDecoder_LiteralLengthOverflow_ReturnsFailureInsteadOfThrowing()
    {
        Type? decoder = RuntimeType("Microsoft.Xna.Framework.Content.Lz4BlockDecoder");
        if (decoder == null)
            return; // MonoGame.Framework.Reference fallback build has no Lz4BlockDecoder

        MethodInfo method = decoder.GetMethod("TryDecompress", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public)!;
        Assert.NotNull(method);

        // token 0xF0 + 8.5M 0xFF extension bytes + terminator: int accumulator wraps negative before the fix.
        byte[] input = new byte[8_500_003];
        input[0] = 0xF0;
        Array.Fill(input, (byte)0xFF, 1, 8_500_000);
        input[^1] = 0x00;
        input[^2] = 0x00;
        byte[] output = new byte[64];

        object?[] args = [input, 0, input.Length, output, 0, null];
        object? result = method.Invoke(null, args);

        Assert.Equal(false, result);
        Assert.NotNull(args[5]);
        Assert.Contains("overflow", (string)args[5]!, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void XnbPrefetch_ReplacedSameSizeFile_IsNotServedFromStaleCache()
    {
        Type? xnbPrefetch = RuntimeType("Microsoft.Xna.Framework.Content.XnbPrefetch");
        if (xnbPrefetch == null)
            return;

        string root = Path.Combine(Path.GetTempPath(), "stmapi-xnb-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(root, "Maps"));
        try
        {
            string path = Path.Combine(root, "Maps", "Test.xnb");
            File.WriteAllBytes(path, BuildLz4Xnb("AAAAA"u8.ToArray()));

            InvokeStatic(xnbPrefetch, "Clear");
            Assert.Equal(true, InvokeStatic(xnbPrefetch, "ScheduleContentLoad", root, (object)new[] { "Maps/Test" }, null!, ""));
            Assert.Equal(true, InvokeStatic(xnbPrefetch, "WaitIdle", 10000));

            byte[]? first = InvokeTake(xnbPrefetch, root, "Maps/Test", 5);
            Assert.NotNull(first);
            Assert.Equal("AAAAA"u8.ToArray(), first);

            // Replace the asset with different bytes of the same decompressed size and a newer timestamp.
            File.WriteAllBytes(path, BuildLz4Xnb("BBBBB"u8.ToArray()));
            File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddSeconds(5));

            byte[]? second = InvokeTake(xnbPrefetch, root, "Maps/Test", 5);
            Assert.Null(second);
        }
        finally
        {
            InvokeStatic(xnbPrefetch, "Clear");
            try { Directory.Delete(root, recursive: true); } catch { }
        }
    }

    [Fact]
    public void XnbPrefetch_UnconsumedOneShotPayloads_AreReleasedWhenQueueDrains()
    {
        Type? xnbPrefetch = RuntimeType("Microsoft.Xna.Framework.Content.XnbPrefetch");
        if (xnbPrefetch == null)
            return;

        string root = Path.Combine(Path.GetTempPath(), "stmapi-xnb-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(root, "Characters"));
        try
        {
            File.WriteAllBytes(Path.Combine(root, "Characters", "Test.xnb"), BuildLz4Xnb("CCCCC"u8.ToArray()));

            InvokeStatic(xnbPrefetch, "Clear");
            Assert.Equal(true, InvokeStatic(xnbPrefetch, "ScheduleContentLoad", root, (object)new[] { "Maps/Missing" }, (object)new[] { "Characters/Test" }, ""));
            Assert.Equal(true, InvokeStatic(xnbPrefetch, "WaitIdle", 10000));

            // Never claimed: the one-shot payload must not stay cached after the batch drained.
            Assert.Null(InvokeTake(xnbPrefetch, root, "Characters/Test", 5));

            FieldInfo entriesField = xnbPrefetch.GetField("Entries", BindingFlags.Static | BindingFlags.NonPublic)!;
            var entries = (IDictionary)entriesField.GetValue(null)!;
            Assert.Empty(entries.Keys.Cast<object>());
        }
        finally
        {
            InvokeStatic(xnbPrefetch, "Clear");
            try { Directory.Delete(root, recursive: true); } catch { }
        }
    }

    [Fact]
    public void XnbPrefetch_ClaimingQueuedEntries_KeepsEntryCountConsistent()
    {
        Type? xnbPrefetch = RuntimeType("Microsoft.Xna.Framework.Content.XnbPrefetch");
        if (xnbPrefetch == null)
            return;

        string root = Path.Combine(Path.GetTempPath(), "stmapi-xnb-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(root, "Maps"));
        try
        {
            const int mapCount = 120;
            string[] maps = new string[mapCount];
            for (int i = 0; i < mapCount; i++)
            {
                maps[i] = "Maps/Map" + i;
                File.WriteAllBytes(Path.Combine(root, "Maps", "Map" + i + ".xnb"), BuildLz4Xnb("12345678"u8.ToArray()));
            }

            InvokeStatic(xnbPrefetch, "Clear");
            Assert.Equal(true, InvokeStatic(xnbPrefetch, "ScheduleContentLoad", root, (object)maps, null!, ""));
            // Immediately claim the tail of the queue so at least some entries are still Queued and get claimed.
            for (int i = mapCount - 20; i < mapCount; i++)
                _ = InvokeTake(xnbPrefetch, root, maps[i], 8);
            Assert.Equal(true, InvokeStatic(xnbPrefetch, "WaitIdle", 15000));

            FieldInfo countField = xnbPrefetch.GetField("entryCount", BindingFlags.Static | BindingFlags.NonPublic)!;
            FieldInfo entriesField = xnbPrefetch.GetField("Entries", BindingFlags.Static | BindingFlags.NonPublic)!;
            int entryCount = (int)countField.GetValue(null)!;
            var entries = (IDictionary)entriesField.GetValue(null)!;
            Assert.Equal(entries.Count, entryCount);
        }
        finally
        {
            InvokeStatic(xnbPrefetch, "Clear");
            try { Directory.Delete(root, recursive: true); } catch { }
        }
    }

    private static byte[]? InvokeTake(Type xnbPrefetch, string root, string assetName, int decompressedSize)
    {
        MethodInfo take = xnbPrefetch.GetMethod("TakeDecompressed", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public)!;
        return (byte[]?)take.Invoke(null, [root, assetName, decompressedSize]);
    }

    private static object? InvokeStatic(Type type, string name, params object?[] args)
    {
        MethodInfo method = type.GetMethods(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)
            .First(m => m.Name == name && m.GetParameters().Length == args.Length);
        return method.Invoke(null, args);
    }

    /// <summary>Builds a minimal LZ4-compressed XNB file whose payload is a single literal sequence.</summary>
    private static byte[] BuildLz4Xnb(byte[] payload)
    {
        var block = new List<byte>(payload.Length + 8);
        int literalLength = payload.Length;
        if (literalLength < 15)
        {
            block.Add((byte)(literalLength << 4));
        }
        else
        {
            block.Add(0xF0);
            int remaining = literalLength - 15;
            while (remaining >= 255)
            {
                block.Add(255);
                remaining -= 255;
            }
            block.Add((byte)remaining);
        }
        block.AddRange(payload);

        byte[] file = new byte[14 + block.Count];
        file[0] = (byte)'X';
        file[1] = (byte)'N';
        file[2] = (byte)'B';
        file[3] = (byte)'w';
        file[4] = 5;
        file[5] = 0x40; // LZ4 compressed
        WriteInt32(file, 6, file.Length);
        WriteInt32(file, 10, payload.Length);
        block.CopyTo(file, 14);
        return file;
    }

    private static void WriteInt32(byte[] buffer, int offset, int value)
    {
        buffer[offset] = (byte)value;
        buffer[offset + 1] = (byte)(value >> 8);
        buffer[offset + 2] = (byte)(value >> 16);
        buffer[offset + 3] = (byte)(value >> 24);
    }
}
