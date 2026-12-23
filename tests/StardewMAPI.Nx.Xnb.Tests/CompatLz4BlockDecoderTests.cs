using System.Reflection;
using System.Text;
using Xunit;

namespace StardewMAPI.Nx.Xnb.Tests;

/// <summary>
/// Host verification of the compat MonoGame runtime LZ4 path (native/monogame-compat, patch
/// monogame-asset-load.patch): ContentManager.GetContentReaderFromXnb decodes raw-LZ4 XNB payloads with the
/// bounded single-pass Lz4BlockDecoder (replacing MonoGame's Lz4DecoderStream goto state machine, which
/// mis-decoded on the Switch under Mono LLVM AOT) and XnbPrefetch.DecodeXnbPayload uses the same decoder.
/// Runs against the locally built compat DLL (native/monogame-compat/out/MonoGame.Framework.dll or
/// build/mgmanaged/bin/Release/MonoGame.Framework.dll, or MONOGAME_COMPAT_DLL); returns quietly when the compat
/// DLL has not been built on this machine.
/// </summary>
public sealed class CompatLz4BlockDecoderTests
{
    private static string? FindCompatDll()
    {
        string? fromEnv = Environment.GetEnvironmentVariable("MONOGAME_COMPAT_DLL");
        if (!string.IsNullOrEmpty(fromEnv) && File.Exists(fromEnv))
        {
            return fromEnv;
        }

        for (DirectoryInfo? dir = new(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
        {
            foreach (string relative in new[]
            {
                Path.Combine("native", "monogame-compat", "out", "MonoGame.Framework.dll"),
                Path.Combine("native", "monogame-compat", "build", "mgmanaged", "bin", "Release", "MonoGame.Framework.dll"),
            })
            {
                string candidate = Path.Combine(dir.FullName, relative);
                if (File.Exists(candidate))
                {
                    return candidate;
                }
            }
        }

        return null;
    }

    private sealed class Services : IServiceProvider
    {
        public object? GetService(Type serviceType) => null;
    }

    private sealed class Compat
    {
        private const BindingFlags NonPublic = BindingFlags.NonPublic | BindingFlags.Static;
        private readonly Type contentManagerType;
        private readonly MethodInfo getContentReaderFromXnb;
        private readonly MethodInfo? decodeXnbPayload;

        public Compat(string dllPath)
        {
            Assembly assembly = Assembly.LoadFrom(dllPath);
            contentManagerType = assembly.GetType("Microsoft.Xna.Framework.Content.ContentManager", throwOnError: true)!;
            getContentReaderFromXnb = contentManagerType.GetMethod("GetContentReaderFromXnb", BindingFlags.NonPublic | BindingFlags.Instance)
                ?? throw new MissingMethodException("ContentManager.GetContentReaderFromXnb");
            decodeXnbPayload = assembly.GetType("Microsoft.Xna.Framework.Content.XnbPrefetch", throwOnError: true)!
                .GetMethod("DecodeXnbPayload", NonPublic);
            Assert.NotNull(decodeXnbPayload);
        }

        /// <summary>Runs the compat ContentManager.GetContentReaderFromXnb on the bytes and returns the decompressed payload stream.</summary>
        public byte[] ReadPayload(byte[] fileBytes, string assetName)
        {
            object contentManager = Activator.CreateInstance(contentManagerType, new Services(), "C:/nonexistent")!;
            using var stream = new MemoryStream(fileBytes, writable: false);
            using var xnbReader = new BinaryReader(stream);
            object reader;
            try
            {
                reader = getContentReaderFromXnb.Invoke(contentManager, new object?[] { assetName, stream, xnbReader, new Action<IDisposable>(_ => { }) })!;
            }
            catch (TargetInvocationException tie) when (tie.InnerException != null)
            {
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(tie.InnerException).Throw();
                throw;
            }

            using var contentReader = (BinaryReader)reader;
            using var copy = new MemoryStream();
            contentReader.BaseStream.CopyTo(copy);
            return copy.ToArray();
        }

        public byte[]? DecodeXnbPayload(byte[] fileBytes)
        {
            try
            {
                return (byte[]?)decodeXnbPayload!.Invoke(null, new object?[] { fileBytes });
            }
            catch (TargetInvocationException tie) when (tie.InnerException != null)
            {
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(tie.InnerException).Throw();
                throw;
            }
        }
    }

    private static byte[] BuildStringPayload(string text)
        => SyntheticXnb.BuildPayload(SyntheticXnb.XnaStringReader, SyntheticXnb.StringData(text));

    private static byte[] BuildLz4Xnb(out byte[] payload, string? text = null)
    {
        var builder = new StringBuilder();
        for (int i = 0; i < 400; i++)
        {
            builder.Append(text ?? "spring 27 year 1: the quick brown fox jumps over the lazy dog. ");
        }

        payload = BuildStringPayload(builder.ToString());
        Result<XnbTranscodeResult> result = XnbLz4Transcoder.ToLz4(SyntheticXnb.BuildLzxXnb(payload));
        Assert.True(result.IsSuccess, result.Error);
        Assert.Equal(XnbCompression.Lz4, result.Value.OutputCompression);
        return result.Value.Bytes;
    }

    [Fact]
    public void CompatContentManager_Lz4Xnb_DecodesPayloadByteIdentically()
    {
        string? dll = FindCompatDll();
        if (dll is null)
        {
            return;
        }

        var compat = new Compat(dll);
        byte[] lz4 = BuildLz4Xnb(out byte[] payload);

        byte[] viaLz4 = compat.ReadPayload(lz4, "Data\\CompatTest");
        Assert.Equal(payload, viaLz4);
        Assert.True(viaLz4.Length > 0);
        Assert.Equal(payload[0], viaLz4[0]);

        byte[]? prefetched = compat.DecodeXnbPayload(lz4);
        Assert.NotNull(prefetched);
        Assert.Equal(payload, prefetched);
    }

    [Fact]
    public void CompatContentManager_MalformedLz4Xnb_ThrowsInformativeContentLoadException()
    {
        string? dll = FindCompatDll();
        if (dll is null)
        {
            return;
        }

        var compat = new Compat(dll);
        byte[] valid = BuildLz4Xnb(out _);
        int declaredLength = BitConverter.ToInt32(valid, 6);
        int declaredSize = BitConverter.ToInt32(valid, 10);
        const string assetName = "Maps\\BrokenLz4";

        var cases = new List<(string Name, byte[] Bytes)>();
        byte[] longer = (byte[])valid.Clone();
        BitConverter.TryWriteBytes(longer.AsSpan(6, 4), declaredLength + 100);
        cases.Add(("declared length > file", longer));

        byte[] shortHeader = (byte[])valid.Clone();
        BitConverter.TryWriteBytes(shortHeader.AsSpan(6, 4), 10);
        cases.Add(("declared length < 14", shortHeader));

        byte[] zeroSize = (byte[])valid.Clone();
        BitConverter.TryWriteBytes(zeroSize.AsSpan(10, 4), 0);
        cases.Add(("decompressed size 0", zeroSize));

        byte[] oversized = (byte[])valid.Clone();
        BitConverter.TryWriteBytes(oversized.AsSpan(10, 4), declaredSize + 64);
        cases.Add(("decompressed size too large", oversized));

        byte[] badOffset = (byte[])valid.Clone();
        badOffset[14] = 0x00;
        badOffset[15] = 0x00;
        badOffset[16] = 0x00;
        cases.Add(("zero match offset", badOffset));

        byte[] truncated = valid.AsSpan(0, valid.Length - 10).ToArray();
        cases.Add(("truncated payload", truncated));

        foreach ((string name, byte[] bytes) in cases)
        {
            Exception ex = Record.Exception(() => compat.ReadPayload(bytes, assetName));
            Assert.True(ex is not null, $"'{name}': expected ContentLoadException");
            Assert.Equal("ContentLoadException", ex!.GetType().Name);
            Assert.Contains(assetName, ex.Message, StringComparison.Ordinal);
            Assert.Contains("LZ4", ex.Message, StringComparison.Ordinal);

            Assert.Null(compat.DecodeXnbPayload(bytes));
        }
    }
}
