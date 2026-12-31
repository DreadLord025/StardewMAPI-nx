using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using Xunit;

// These tests inspect the process-wide ContentEviction queue; serialize against ContentCacheTuning's
// concurrent Pump stress test so another collection cannot drain a queued resource mid-assertion.
[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace StardewMAPI.Nx.ModContent.Tests;

/// <summary>
/// Round-2 regression tests for the managed MonoGame compat runtime. They use reflection plus
/// Reflection.Emit because these types live in MonoGame.Framework.dll (or its Reference fallback).
/// Tests return early when the compat-only type/member is absent (reference fallback build).
/// </summary>
public sealed class MonoGameCompatRound2Tests
{
    private const string MonoGameAssembly = "MonoGame.Framework";

    private static Type? RuntimeType(string fullName)
    {
        return Type.GetType(fullName + ", " + MonoGameAssembly);
    }

    private static FieldInfo InstanceField(Type type, string name)
    {
        return type.GetField(name, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)!;
    }

    private static MethodInfo PrivateMethod(Type type, string name, BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic)
    {
        return type.GetMethod(name, flags)!;
    }

    [Fact]
    public void GraphicsFinalizers_DeferNativeDestroyToContentEviction()
    {
        Type? contentEviction = RuntimeType("Microsoft.Xna.Framework.Content.ContentEviction");
        if (contentEviction == null)
            return;

        MethodInfo pump = contentEviction.GetMethod("Pump", BindingFlags.Static | BindingFlags.Public)!;
        PropertyInfo hasPending = contentEviction.GetProperty("HasPendingDisposals", BindingFlags.Static | BindingFlags.Public)!;
        pump.Invoke(null, null);
        Assert.False((bool)hasPending.GetValue(null)!);

        string[] resourceTypes =
        [
            "Microsoft.Xna.Framework.Graphics.VertexBuffer",
            "Microsoft.Xna.Framework.Graphics.IndexBuffer",
            "Microsoft.Xna.Framework.Graphics.Shader",
            "Microsoft.Xna.Framework.Graphics.ConstantBuffer",
        ];

        foreach (string typeName in resourceTypes)
        {
            Type? type = RuntimeType(typeName);
            if (type == null)
                continue;

            object resource = RuntimeHelpers.GetUninitializedObject(type);
            GC.SuppressFinalize(resource);
            if (typeName.EndsWith("Shader", StringComparison.Ordinal))
            {
                FieldInfo cacheField = InstanceField(type, "_cache");
                cacheField.SetValue(resource, Activator.CreateInstance(cacheField.FieldType));
            }

            MethodInfo? disposeBool = type.GetMethod("Dispose", BindingFlags.Instance | BindingFlags.NonPublic, null, [typeof(bool)], null);
            Assert.NotNull(disposeBool);
            disposeBool!.Invoke(resource, [false]);

            Assert.True((bool)hasPending.GetValue(null)!, typeName + " finalizer path must queue a deferred release");
            pump.Invoke(null, null);
            Assert.False((bool)hasPending.GetValue(null)!);
            Assert.True((bool)type.GetProperty("IsDisposed")!.GetValue(resource)!, typeName + " deferred Dispose(true) did not run");
        }
    }

    [Fact]
    public void Lz4BlockDecoder_MaxPayload_IsAlignedWith64MiB()
    {
        Type? decoder = RuntimeType("Microsoft.Xna.Framework.Content.Lz4BlockDecoder");
        if (decoder == null)
            return;

        FieldInfo? field = decoder.GetField("MaxPayloadBytes", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
        if (field == null)
            return;
        Assert.Equal(64 * 1024 * 1024, (int)field.GetValue(null)!);
    }

    [Fact]
    public void ContentManager_Lz4TinyStreamDeclaringLargePayload_RejectsBeforeAllocation()
    {
        Type? contentManager = RuntimeType("Microsoft.Xna.Framework.Content.ContentManager");
        if (contentManager == null)
            return;

        MethodInfo? decode = contentManager.GetMethod("DecodeLz4XnbPayload", BindingFlags.Instance | BindingFlags.NonPublic);
        if (decode == null)
            return;

        object manager = RuntimeHelpers.GetUninitializedObject(contentManager);
        GC.SuppressFinalize(manager);
        using var tiny = new MemoryStream(new byte[16]);
        int xnbLength = 14 + (60 * 1024 * 1024); // under the 64 MiB cap, far larger than the stream

        long before = GC.GetAllocatedBytesForCurrentThread();
        TargetInvocationException ex = Assert.Throws<TargetInvocationException>(() =>
            decode.Invoke(manager, ["Maps/Test", tiny, xnbLength, 1024]));
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal("ContentLoadException", ex.InnerException?.GetType().Name);
        Assert.True(allocated < 1024 * 1024, $"rejecting a truncated LZ4 XNB allocated {allocated} bytes");
    }

    [Fact]
    public void XnbPrefetch_LzxTinyFileDeclaring64MiB_DoesNotPreallocate()
    {
        Type? xnbPrefetch = RuntimeType("Microsoft.Xna.Framework.Content.XnbPrefetch");
        if (xnbPrefetch == null)
            return;

        MethodInfo? decode = xnbPrefetch.GetMethod("DecodeXnbPayload", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
        if (decode == null)
            return;

        byte[] file = new byte[15];
        file[0] = (byte)'X';
        file[1] = (byte)'N';
        file[2] = (byte)'B';
        file[3] = (byte)'w';
        file[4] = 5;
        file[5] = 0x80; // LZX compressed
        WriteInt32(file, 6, file.Length);
        WriteInt32(file, 10, 64 * 1024 * 1024);
        file[14] = 0; // truncated LZX chunk header

        long before = GC.GetAllocatedBytesForCurrentThread();
        object? result = decode.Invoke(null, [file]);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Null(result);
        Assert.True(allocated < 2 * 1024 * 1024, $"malformed LZX prefetch allocated {allocated} bytes");
    }

    [Fact]
    public void LzxDecoderStream_InvalidSizes_ThrowContentLoadException()
    {
        Type? streamType = RuntimeType("MonoGame.Framework.Utilities.LzxDecoderStream");
        if (streamType == null)
            return;

        object?[][] cases =
        [
            [new MemoryStream(new byte[16]), -1, 16],
            [new MemoryStream(new byte[16]), 0, 16],
            [new MemoryStream(new byte[16]), 0x7FFFFFF0, 16],
            [new MemoryStream(new byte[2]), 64, 16], // compressed size past end of stream
        ];

        foreach (object?[] args in cases)
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            TargetInvocationException ex = Assert.Throws<TargetInvocationException>(() =>
                Activator.CreateInstance(streamType, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null, args, null));
            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

            Assert.Equal("ContentLoadException", ex.InnerException?.GetType().Name);
            Assert.True(allocated < 1024 * 1024, $"rejecting an invalid LZX header allocated {allocated} bytes");
        }
    }

    [Fact]
    public void AudioInterop_FormatExUsesHeaderLength()
    {
        Type? mga = Type.GetType("MonoGame.Interop.MGA, " + MonoGameAssembly);
        if (mga == null)
            return;

        MethodInfo? ex = mga.GetMethod("Buffer_InitializeFormatEx", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
        Assert.NotNull(ex);
        ParameterInfo[] parameters = ex!.GetParameters();
        Assert.Equal(7, parameters.Length);
        Assert.Equal(typeof(int), parameters[2].ParameterType);
    }

    [Fact]
    public void SoundEffect_PlatformInitializeFormat_RejectsShortHeader()
    {
        Type? soundEffect = RuntimeType("Microsoft.Xna.Framework.Audio.SoundEffect");
        if (soundEffect == null)
            return;

        MethodInfo? init = soundEffect.GetMethod("PlatformInitializeFormat", BindingFlags.Instance | BindingFlags.NonPublic);
        if (init == null)
            return;

        object instance = RuntimeHelpers.GetUninitializedObject(soundEffect);
        GC.SuppressFinalize(instance);
        object?[] args = [new byte[4], new byte[16], 16, 0, 0];
        long before = GC.GetAllocatedBytesForCurrentThread();
        TargetInvocationException ex = Assert.Throws<TargetInvocationException>(() => init.Invoke(instance, args));
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal("InvalidDataException", ex.InnerException?.GetType().Name);
        Assert.True(allocated < 256 * 1024, $"rejecting a short SoundEffect header allocated {allocated} bytes");
    }

    [Fact]
    public void SoundEffect_VorbisGranuleOverflow_IsNotTrusted()
    {
        Type? soundEffect = RuntimeType("Microsoft.Xna.Framework.Audio.SoundEffect");
        if (soundEffect == null)
            return;

        MethodInfo? estimate = soundEffect.GetMethod("EstimateVorbisPcmBytes", BindingFlags.Static | BindingFlags.NonPublic, null, [typeof(byte[])], null);
        if (estimate == null)
            return;

        byte[] overflow = BuildOggIdentificationPage(0x4000000000000001UL, 2, 44100);
        Assert.Equal(0L, (long)estimate.Invoke(null, [overflow])!);

        byte[] normal = BuildOggIdentificationPage(88200UL, 2, 44100);
        Assert.Equal(88200L * 2 * 2, (long)estimate.Invoke(null, [normal])!);
    }

    [Fact]
    public void SoundEffect_TruncatedWavDeclaringHugeChunk_RejectsWithoutLargeAllocation()
    {
        Type? soundEffect = RuntimeType("Microsoft.Xna.Framework.Audio.SoundEffect");
        if (soundEffect == null)
            return;

        MethodInfo? load = soundEffect.GetMethod("PlatformLoadAudioStream", BindingFlags.Instance | BindingFlags.NonPublic);
        if (load == null)
            return;

        byte[] wav = new byte[20];
        "RIFF"u8.CopyTo(wav.AsSpan(0, 4));
        WriteInt32(wav, 4, 12);
        "WAVE"u8.CopyTo(wav.AsSpan(8, 4));
        "data"u8.CopyTo(wav.AsSpan(12, 4));
        WriteInt32(wav, 16, 256 * 1024 * 1024);

        object instance;
        try
        {
            instance = RuntimeHelpers.GetUninitializedObject(soundEffect);
        }
        catch
        {
            return;
        }

        // The test object is uninitialized: suppress its finalizer so it never touches the native
        // MGA.System static state when collected on the host (no mgruntime library).
        GC.SuppressFinalize(instance);

        using var stream = new MemoryStream(wav);
        object?[] args = [stream, null];
        long before = GC.GetAllocatedBytesForCurrentThread();
        TargetInvocationException ex = Assert.Throws<TargetInvocationException>(() => load.Invoke(instance, args));
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal("InvalidDataException", ex.InnerException?.GetType().Name);
        Assert.True(allocated < 1024 * 1024, $"rejecting a truncated WAV chunk allocated {allocated} bytes");
    }

    [Fact]
    public void Texture2D_SetImageSize_KeepsAllocatedDimensions()
    {
        Type? textureType = RuntimeType("Microsoft.Xna.Framework.Graphics.Texture2D");
        if (textureType == null || textureType.GetMethod("SetImageSize") == null)
            return;

        FieldInfo? actualWidthCheck = textureType.GetField("<ActualWidth>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic);
        FieldInfo? widthCheck = textureType.GetField("width", BindingFlags.Instance | BindingFlags.NonPublic);
        if (actualWidthCheck == null || widthCheck == null)
            return;

        object texture = RuntimeHelpers.GetUninitializedObject(textureType);
        GC.SuppressFinalize(texture);
        FieldInfo actualWidthField = InstanceField(textureType, "<ActualWidth>k__BackingField");
        FieldInfo actualHeightField = InstanceField(textureType, "<ActualHeight>k__BackingField");
        FieldInfo widthField = InstanceField(textureType, "width");
        FieldInfo heightField = InstanceField(textureType, "height");
        actualWidthField.SetValue(texture, 512);
        actualHeightField.SetValue(texture, 512);
        widthField.SetValue(texture, 512);
        heightField.SetValue(texture, 512);

        MethodInfo setImageSize = textureType.GetMethod("SetImageSize")!;
        setImageSize.Invoke(texture, [64, 64]);
        Assert.Equal(64, (int)widthField.GetValue(texture)!);
        Assert.Equal(512, (int)actualWidthField.GetValue(texture)!);

        setImageSize.Invoke(texture, [32, 32]);
        Assert.Equal(32, (int)heightField.GetValue(texture)!);
        Assert.Equal(512, (int)actualWidthField.GetValue(texture)!);
        Assert.Equal(512, (int)actualHeightField.GetValue(texture)!);

        TargetInvocationException tooBig = Assert.Throws<TargetInvocationException>(() => setImageSize.Invoke(texture, [1024, 32]));
        Assert.IsType<ArgumentOutOfRangeException>(tooBig.InnerException);
    }

    [Fact]
    public void Texture2D_CopyFromTexture_RejectsMismatchedAllocatedDimensions()
    {
        Type? textureType = RuntimeType("Microsoft.Xna.Framework.Graphics.Texture2D");
        if (textureType == null || textureType.GetMethod("CopyFromTexture") == null)
            return;

        object target = RuntimeHelpers.GetUninitializedObject(textureType);
        object source = RuntimeHelpers.GetUninitializedObject(textureType);
        GC.SuppressFinalize(target);
        GC.SuppressFinalize(source);
        FieldInfo actualWidthField = InstanceField(textureType, "<ActualWidth>k__BackingField");
        FieldInfo actualHeightField = InstanceField(textureType, "<ActualHeight>k__BackingField");
        actualWidthField.SetValue(target, 64);
        actualHeightField.SetValue(target, 64);
        actualWidthField.SetValue(source, 128);
        actualHeightField.SetValue(source, 64);

        MethodInfo copy = textureType.GetMethod("CopyFromTexture")!;
        TargetInvocationException ex = Assert.Throws<TargetInvocationException>(() => copy.Invoke(target, [source]));
        Assert.IsType<ArgumentException>(ex.InnerException);
    }

    [Fact]
    public async Task ContentManager_LoadDoesNotHoldLockAcrossReadAndDisposeIsSerialized()
    {
        Type? contentManager = RuntimeType("Microsoft.Xna.Framework.Content.ContentManager");
        if (contentManager == null || contentManager.GetMethod("Load") == null || contentManager.GetProperty("LoadedAssetCount") == null)
            return;

        AssemblyBuilder assembly = AssemblyBuilder.DefineDynamicAssembly(new AssemblyName("CompatContentManagerTestAsm"), AssemblyBuilderAccess.Run);
        ModuleBuilder module = assembly.DefineDynamicModule("CompatContentManagerTestAsm");
        TypeBuilder typeBuilder = module.DefineType("CompatTestContentManager", TypeAttributes.Public | TypeAttributes.Class, contentManager);
        FieldBuilder nextStreamField = typeBuilder.DefineField("NextStream", typeof(Stream), FieldAttributes.Public | FieldAttributes.Static);

        ConstructorInfo? baseCtor = contentManager.GetConstructor(BindingFlags.Instance | BindingFlags.Public, null, [typeof(IServiceProvider)], null);
        Assert.NotNull(baseCtor);
        ConstructorBuilder ctorBuilder = typeBuilder.DefineConstructor(MethodAttributes.Public, CallingConventions.Standard, [typeof(IServiceProvider)]);
        ILGenerator ctorIl = ctorBuilder.GetILGenerator();
        ctorIl.Emit(OpCodes.Ldarg_0);
        ctorIl.Emit(OpCodes.Ldarg_1);
        ctorIl.Emit(OpCodes.Call, baseCtor!);
        ctorIl.Emit(OpCodes.Ret);

        MethodBuilder openStream = typeBuilder.DefineMethod(
            "OpenStream",
            MethodAttributes.Family | MethodAttributes.Virtual | MethodAttributes.HideBySig,
            typeof(Stream),
            [typeof(string)]);
        ILGenerator openIl = openStream.GetILGenerator();
        openIl.Emit(OpCodes.Ldsfld, nextStreamField);
        openIl.Emit(OpCodes.Ret);

        Type dynamicType = typeBuilder.CreateType()!;
        FieldInfo nextStream = dynamicType.GetField("NextStream")!;
        var blocking = new BlockingReadStream();
        nextStream.SetValue(null, blocking);

        object manager = Activator.CreateInstance(dynamicType, [new EmptyServices()])!;
        MethodInfo load = contentManager.GetMethod("Load")!.MakeGenericMethod(typeof(object));
        PropertyInfo loadedCount = contentManager.GetProperty("LoadedAssetCount")!;

        Task<object?> loadTask = Task.Run(() =>
        {
            try
            {
                return load.Invoke(manager, ["Test/Asset"]) as object;
            }
            catch (TargetInvocationException ex)
            {
                return ex.InnerException;
            }
        });

        Task<int>? countTask = null;
        Task? disposeTask = null;
        try
        {
            await Task.Run(() => Assert.True(blocking.Entered.Wait(5000), "Load did not reach the stream read"));

            countTask = Task.Run(() => (int)loadedCount.GetValue(manager)!);
            Task countCompleted = await Task.WhenAny(countTask, Task.Delay(500));
            Assert.True(countCompleted == countTask, "LoadedAssetCount blocked behind ReadAsset: Load still holds _contentLock");

            disposeTask = Task.Run(() => ((IDisposable)manager).Dispose());
            Task disposeCompleted = await Task.WhenAny(disposeTask, Task.Delay(500));
            Assert.True(disposeCompleted == disposeTask, "Dispose blocked behind ReadAsset");
        }
        finally
        {
            blocking.Release();
            nextStream.SetValue(null, null);
            await Task.WhenAny(loadTask, Task.Delay(5000));
            if (countTask != null)
                await Task.WhenAny(countTask, Task.Delay(5000));
            if (disposeTask != null)
                await Task.WhenAny(disposeTask, Task.Delay(5000));
            try { ((IDisposable)manager).Dispose(); } catch { }
        }
    }

    private static byte[] BuildOggIdentificationPage(ulong granule, int channels, int sampleRate)
    {
        byte[] page = new byte[28 + 30];
        page[0] = (byte)'O';
        page[1] = (byte)'g';
        page[2] = (byte)'g';
        page[3] = (byte)'S';
        for (int i = 0; i < 8; i++)
            page[6 + i] = (byte)(granule >> (8 * i));
        page[14] = 1; // serial
        page[26] = 1; // one segment
        page[27] = 30; // 30-byte identification payload
        int p = 28;
        page[p] = 1;
        page[p + 1] = (byte)'v';
        page[p + 2] = (byte)'o';
        page[p + 3] = (byte)'r';
        page[p + 4] = (byte)'b';
        page[p + 5] = (byte)'i';
        page[p + 6] = (byte)'s';
        page[p + 11] = (byte)channels;
        page[p + 12] = (byte)sampleRate;
        page[p + 13] = (byte)(sampleRate >> 8);
        page[p + 14] = (byte)(sampleRate >> 16);
        page[p + 15] = (byte)(sampleRate >> 24);
        return page;
    }

    private static void WriteInt32(byte[] buffer, int offset, int value)
    {
        buffer[offset] = (byte)value;
        buffer[offset + 1] = (byte)(value >> 8);
        buffer[offset + 2] = (byte)(value >> 16);
        buffer[offset + 3] = (byte)(value >> 24);
    }

    private sealed class EmptyServices : IServiceProvider
    {
        public object? GetService(Type serviceType) => null;
    }

    private sealed class BlockingReadStream : Stream
    {
        private readonly ManualResetEventSlim _entered = new(false);
        private readonly ManualResetEventSlim _release = new(false);

        public ManualResetEventSlim Entered => _entered;

        public void Release() => _release.Set();

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override void Flush()
        {
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            _entered.Set();
            _release.Wait(TimeSpan.FromSeconds(10));
            return 0;
        }

        public override int ReadByte()
        {
            _entered.Set();
            _release.Wait(TimeSpan.FromSeconds(10));
            return -1;
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
