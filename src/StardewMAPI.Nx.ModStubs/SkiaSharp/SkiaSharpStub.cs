// Minimal API-compatible stand-in for SkiaSharp 2.80.0.0 (assembly identity SkiaSharp 2.80.0.0).
// StardewUI's AssetPreloader.PreloadTextureData decodes PNG sprite data with
// SKBitmap.Decode(byte[]) -> Pixels (SKColor[]) -> SKPMColor.PreMultiply(SKColor[]) and converts each
// SKPMColor to a Microsoft.Xna.Framework.Color. There is no native libSkiaSharp on Switch, so this
// stub decodes PNGs through the managed StardewMAPI.Nx.ModContent decoder instead. The member shapes
// below match the exact SkiaSharp member refs in StardewUI.dll (checked with Cecil); stage_bake.sh
// stages the compiled SkiaSharp.dll into aot-inputs next to the other mod stubs (Pintail).
// ponytail: PNG decode only, matching ModContent's limits; non-PNG codecs, SKData/SKImageInfo/
// SKSurface/raster and drawing APIs are omitted until a mod in the pack references them.
using System;
using System.IO;

namespace SkiaSharp
{
    public struct SKColor
    {
        public SKColor(byte red, byte green, byte blue, byte alpha = 255)
        {
            this.Red = red;
            this.Green = green;
            this.Blue = blue;
            this.Alpha = alpha;
        }

        public byte Red { get; }

        public byte Green { get; }

        public byte Blue { get; }

        public byte Alpha { get; }
    }

    public struct SKPMColor
    {
        public SKPMColor(byte red, byte green, byte blue, byte alpha)
        {
            this.Red = red;
            this.Green = green;
            this.Blue = blue;
            this.Alpha = alpha;
        }

        public byte Red { get; }

        public byte Green { get; }

        public byte Blue { get; }

        public byte Alpha { get; }

        /// <summary>
        /// Premultiplies straight <see cref="SKColor"/> pixels using Skia's SkMulDiv255Round formula,
        /// byte-identical to desktop libSkiaSharp and to <c>ModContentImages.Premultiply</c>.
        /// </summary>
        public static SKPMColor[] PreMultiply(SKColor[] colors)
        {
            if (colors == null)
            {
                throw new ArgumentNullException(nameof(colors));
            }

            SKPMColor[] premultiplied = GC.AllocateUninitializedArray<SKPMColor>(colors.Length);
            for (int i = 0; i < colors.Length; i++)
            {
                SKColor color = colors[i];
                premultiplied[i] = new SKPMColor(
                    Premultiply(color.Red, color.Alpha),
                    Premultiply(color.Green, color.Alpha),
                    Premultiply(color.Blue, color.Alpha),
                    color.Alpha);
            }

            return premultiplied;
        }

        private static byte Premultiply(byte value, byte alpha)
        {
            int product = (value * alpha) + 128;
            return (byte)((product + (product >> 8)) >> 8);
        }
    }

    public class SKBitmap : IDisposable
    {
        private readonly SKColor[] pixels;

        private SKBitmap(SKColor[] pixels, int width, int height)
        {
            this.pixels = pixels;
            this.Width = width;
            this.Height = height;
        }

        public int Width { get; }

        public int Height { get; }

        /// <summary>Straight (non-premultiplied) pixels, row-major, top-to-bottom.</summary>
        public SKColor[] Pixels => this.pixels;

        /// <summary>Decodes PNG bytes; returns null when the data is not a valid PNG (like SkiaSharp).</summary>
        public static SKBitmap? Decode(byte[]? buffer)
        {
            if (buffer == null)
            {
                return null;
            }

            try
            {
                byte[] rgba = StardewMAPI.Nx.ModContent.PngDecoder.DecodeRgba(buffer, out int width, out int height);
                SKColor[] pixels = GC.AllocateUninitializedArray<SKColor>(width * height);
                for (int i = 0; i < pixels.Length; i++)
                {
                    int offset = i * 4;
                    pixels[i] = new SKColor(rgba[offset], rgba[offset + 1], rgba[offset + 2], rgba[offset + 3]);
                }

                return new SKBitmap(pixels, width, height);
            }
            catch (Exception ex) when (ex is InvalidDataException or OverflowException or ArgumentException)
            {
                return null;
            }
        }

        public static SKBitmap? Decode(Stream? stream)
        {
            if (stream == null)
            {
                return null;
            }

            using var buffer = new MemoryStream();
            stream.CopyTo(buffer);
            return Decode(buffer.ToArray());
        }

        public void Dispose()
        {
        }
    }
}
