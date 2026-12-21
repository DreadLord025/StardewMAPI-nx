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

        byte[] bytes = File.ReadAllBytes(file.FullName);
        try
        {
            return DecodePng(bytes, out width, out height);
        }
        catch (InvalidDataException)
        {
            // Desktop SMAPI: SKBitmap.Decode returns null and LoadRawImageData throws this exact message.
            throw new InvalidDataException($"Failed to load {file.FullName}. This doesn't seem to be a valid PNG image.");
        }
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
