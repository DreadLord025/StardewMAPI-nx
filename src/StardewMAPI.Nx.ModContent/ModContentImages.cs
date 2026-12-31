using System.Runtime.InteropServices;
using Microsoft.Xna.Framework;

namespace StardewMAPI.Nx.ModContent;

/// <summary>
/// Managed replacement for the SkiaSharp PNG decode that SMAPI's <c>ModContentManager.LoadRawImageData</c>
/// performs on the desktop build. Produces the exact same premultiplied <see cref="Color"/> data as desktop
/// SMAPI (SkiaSharp <c>SKBitmap.Decode</c> then <c>SKPMColor.PreMultiply</c>) for PNG files, without any native
/// <c>libSkiaSharp</c> dependency.
/// </summary>
public static class ModContentImages
{
    /// <summary>
    /// Decodes a PNG file into premultiplied, row-major pixels, mirroring desktop SMAPI's
    /// <c>ModContentManager.LoadRawImageData</c>.
    /// </summary>
    /// <param name="file">The PNG file to load.</param>
    /// <param name="width">Receives the image width in pixels.</param>
    /// <param name="height">Receives the image height in pixels.</param>
    /// <returns>The decoded, premultiplied pixels (width * height, top-to-bottom, left-to-right).</returns>
    /// <exception cref="ArgumentNullException"><paramref name="file"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidDataException">The file is not a valid or supported PNG image (message matches desktop SMAPI).</exception>
    public static Color[] LoadRawImageData(FileInfo file, out int width, out int height)
    {
        ArgumentNullException.ThrowIfNull(file);

        if (file.Length > PngDecoder.MaxInputBytes)
        {
            throw new InvalidDataException($"Failed to load {file.FullName}. This doesn't seem to be a valid PNG image.");
        }

        byte[] bytes = File.ReadAllBytes(file.FullName);
        try
        {
            return DecodeImage(bytes, out width, out height);
        }
        catch (InvalidDataException)
        {
            // Desktop SMAPI: SKBitmap.Decode returns null and LoadRawImageData throws this exact message.
            throw new InvalidDataException($"Failed to load {file.FullName}. This doesn't seem to be a valid PNG image.");
        }
    }

    /// <summary>Decodes PNG or WebP bytes (desktop SkiaSharp accepts both, including WebP data named .png).</summary>
    public static Color[] DecodeImage(ReadOnlySpan<byte> image, out int width, out int height)
    {
        if (image.Length > PngDecoder.MaxInputBytes)
        {
            throw new InvalidDataException($"Image input {image.Length} bytes exceeds the supported {PngDecoder.MaxInputBytes} byte input limit.");
        }

        if (IsWebp(image))
        {
            return DecodeWebp(image.ToArray(), out width, out height);
        }

        return DecodePng(image, out width, out height);
    }

    /// <summary>Byte-array overload that decodes WebP in place without an extra full-file copy.</summary>
    internal static Color[] DecodeImage(byte[] image, out int width, out int height)
    {
        ArgumentNullException.ThrowIfNull(image);
        if (image.Length > PngDecoder.MaxInputBytes)
        {
            throw new InvalidDataException($"Image input {image.Length} bytes exceeds the supported {PngDecoder.MaxInputBytes} byte input limit.");
        }

        if (IsWebp(image))
        {
            return DecodeWebp(image, out width, out height);
        }

        return DecodePng(image, out width, out height);
    }

    private static bool IsWebp(ReadOnlySpan<byte> image) =>
        image.Length >= 12 &&
        image[0] == 'R' && image[1] == 'I' && image[2] == 'F' && image[3] == 'F' &&
        image[8] == 'W' && image[9] == 'E' && image[10] == 'B' && image[11] == 'P';

    // 0 = untried, 1 = native bridge answered, -1 = unavailable (desktop hosts have no mgruntime symbols).
    private static int s_NativeWebpState;

    /// <summary>
    /// Decodes WebP (VP8/VP8L/VP8X) via the native libwebp bridge linked into the
    /// Switch runtime (src/native/webp_bridge.c). Decodes directly into the final
    /// pinned <see cref="Color"/> array and premultiplies in native code.
    /// </summary>
    public static Color[] DecodeWebp(byte[] webp, out int width, out int height)
    {
        ArgumentNullException.ThrowIfNull(webp);
        width = 0;
        height = 0;
        if (webp.Length > PngDecoder.MaxInputBytes)
        {
            throw new InvalidDataException("The data is not a valid or supported WebP image.");
        }
        if (Volatile.Read(ref s_NativeWebpState) < 0)
            throw new InvalidDataException("The data is not a valid or supported WebP image.");

        GCHandle srcPin = GCHandle.Alloc(webp, GCHandleType.Pinned);
        GCHandle dstPin = default;
        try
        {
            int w, h;
            try
            {
                if (NativeWebpInfo(srcPin.AddrOfPinnedObject(), (UIntPtr)webp.Length, out w, out h) == 0 ||
                    w <= 0 || h <= 0)
                {
                    Volatile.Write(ref s_NativeWebpState, 1);
                    throw new InvalidDataException("The data is not a valid or supported WebP image.");
                }

                Volatile.Write(ref s_NativeWebpState, 1);
                PngDecoder.ValidateOutputDimensions(w, h);

                Color[] pixels = GC.AllocateUninitializedArray<Color>(checked(w * h));
                dstPin = GCHandle.Alloc(pixels, GCHandleType.Pinned);
                int dw, dh;
                if (NativeWebpDecodeInto(srcPin.AddrOfPinnedObject(), (UIntPtr)webp.Length, dstPin.AddrOfPinnedObject(), (UIntPtr)pixels.Length, out dw, out dh) == 0 ||
                    dw != w || dh != h)
                {
                    throw new InvalidDataException("The data is not a valid or supported WebP image.");
                }

                width = dw;
                height = dh;
                return pixels;
            }
            catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
            {
                Volatile.Write(ref s_NativeWebpState, -1);
                width = 0;
                height = 0;
                throw new InvalidDataException("The data is not a valid or supported WebP image.");
            }
        }
        finally
        {
            if (dstPin.IsAllocated)
            {
                dstPin.Free();
            }

            srcPin.Free();
        }
    }

    [DllImport("mgruntime", EntryPoint = "stmapi_webp_info", CallingConvention = CallingConvention.Cdecl)]
    private static extern int NativeWebpInfo(IntPtr data, UIntPtr length, out int width, out int height);

    [DllImport("mgruntime", EntryPoint = "stmapi_webp_decode_into", CallingConvention = CallingConvention.Cdecl)]
    private static extern int NativeWebpDecodeInto(IntPtr data, UIntPtr length, IntPtr pixels, UIntPtr capacityPixels, out int width, out int height);

    [DllImport("mgruntime", EntryPoint = "stmapi_png_info", CallingConvention = CallingConvention.Cdecl)]
    private static extern int NativePngInfo(IntPtr data, UIntPtr length, out int width, out int height);

    [DllImport("mgruntime", EntryPoint = "stmapi_png_decode_into", CallingConvention = CallingConvention.Cdecl)]
    private static extern int NativePngDecodeInto(IntPtr data, UIntPtr length, IntPtr pixels, UIntPtr capacityPixels, out int width, out int height);

    // 0 = untried, 1 = native bridge answered, -1 = unavailable (desktop hosts have no mgruntime symbols).
    private static int s_NativePngState;

    /// <summary>
    /// Tries the native libpng bridge (src/native/png_bridge.c) when the Switch runtime is
    /// present. Returns false on non-Switch hosts or when the native decoder rejects the
    /// image, so the managed decoder can produce the exact result or detailed error.
    /// </summary>
    private static unsafe bool TryDecodeNativePng(ReadOnlySpan<byte> png, out Color[]? pixels, out int width, out int height)
    {
        pixels = null;
        width = 0;
        height = 0;
        if (Volatile.Read(ref s_NativePngState) < 0 || png.IsEmpty)
        {
            return false;
        }

        try
        {
            fixed (byte* source = png)
            {
                IntPtr data = (IntPtr)source;
                if (NativePngInfo(data, (UIntPtr)png.Length, out int w, out int h) == 0 ||
                    w <= 0 || h <= 0)
                {
                    Volatile.Write(ref s_NativePngState, 1);
                    return false;
                }

                try
                {
                    PngDecoder.ValidateOutputDimensions(w, h);
                }
                catch (InvalidDataException)
                {
                    // Let the managed decoder report the limit error with PNG-prefixed diagnostics.
                    Volatile.Write(ref s_NativePngState, 1);
                    return false;
                }

                Color[] decoded = GC.AllocateUninitializedArray<Color>(checked(w * h));
                fixed (Color* target = decoded)
                {
                    int dw, dh;
                if (NativePngDecodeInto(data, (UIntPtr)png.Length, (IntPtr)target, (UIntPtr)decoded.Length, out dw, out dh) != 0 &&
                        dw == w && dh == h)
                    {
                        Volatile.Write(ref s_NativePngState, 1);
                        pixels = decoded;
                        width = w;
                        height = h;
                        return true;
                    }
                }
            }

            // Native bridge answered but rejected the PNG: fall back to the managed decoder for its
            // exact validation/error semantics (all valid PNGs are supported by both).
            Volatile.Write(ref s_NativePngState, 1);
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            Volatile.Write(ref s_NativePngState, -1);
        }

        return false;
    }

    /// <summary>
    /// Decodes PNG bytes into premultiplied, row-major pixels. Supports 8-bit RGB/RGBA/gray/gray+alpha,
    /// palette (1/2/4/8-bit) and gray (1/2/4/8/16-bit) PNGs, 16-bit RGB/RGBA/gray/gray+alpha, <c>tRNS</c>
    /// transparency, all five scanline filters and Adam7 interlacing.
    /// </summary>
    /// <param name="png">The complete PNG file bytes.</param>
    /// <param name="width">Receives the image width in pixels.</param>
    /// <param name="height">Receives the image height in pixels.</param>
    /// <returns>The decoded, premultiplied pixels (width * height, top-to-bottom, left-to-right).</returns>
    /// <exception cref="InvalidDataException">The data is not a valid or supported PNG image.</exception>
    public static Color[] DecodePng(ReadOnlySpan<byte> png, out int width, out int height)
    {
        if (png.Length > PngDecoder.MaxInputBytes)
        {
            throw new InvalidDataException($"PNG: input {png.Length} bytes exceeds the supported {PngDecoder.MaxInputBytes} byte input limit.");
        }

        if (TryDecodeNativePng(png, out Color[]? nativePixels, out width, out height))
        {
            return nativePixels!;
        }

        byte[] rgba = PngDecoder.DecodeRgba(png, out width, out height);
        return ToPremultipliedColors(rgba);
    }

    /// <summary>Converts straight RGBA8 bytes to premultiplied <see cref="Color"/> pixels using SkiaSharp's rounding.</summary>
    internal static Color[] ToPremultipliedColors(byte[] rgba)
    {
        int pixelCount = rgba.Length / 4;
        Color[] pixels = GC.AllocateUninitializedArray<Color>(pixelCount);
        for (int i = 0; i < pixelCount; i++)
        {
            int offset = i * 4;
            byte alpha = rgba[offset + 3];
            pixels[i] = new Color(
                Premultiply(rgba[offset], alpha),
                Premultiply(rgba[offset + 1], alpha),
                Premultiply(rgba[offset + 2], alpha),
                alpha);
        }

        return pixels;
    }

    /// <summary>
    /// Skia's <c>SkMulDiv255Round</c> premultiply (<c>(v*a + 128) + ((v*a + 128) >> 8)) >> 8</c>), byte-for-byte
    /// identical to <c>SKPMColor.PreMultiply</c> for every channel/alpha pair (verified against libSkiaSharp).
    /// </summary>
    internal static byte Premultiply(byte value, byte alpha)
    {
        int product = (value * alpha) + 128;
        return (byte)((product + (product >> 8)) >> 8);
    }
}
