using System.Diagnostics.CodeAnalysis;
using Microsoft.Xna.Framework;
using SkiaSharp;
using StardewModdingAPI.Framework.Content;

namespace StardewModdingAPI.Framework.ContentManagers;

/// <summary>
/// Stub mirror of SMAPI 4.5.2's <c>ModContentManager.LoadRawImageData(FileInfo, bool)</c> body (SkiaSharp decode +
/// premultiply + RawTextureData construction) plus a public test entry point.
/// </summary>
public sealed partial class ModContentManager : BaseContentManager
{
    /// <summary>Unrelated method that must survive the patch untouched.</summary>
    public static int Ping() => 42;

    /// <summary>Test entry point that calls the private target method.</summary>
    public IRawTextureData LoadForTest(FileInfo file, bool forRawData = false) => this.LoadRawImageData(file, forRawData);

    private IRawTextureData LoadRawImageData(FileInfo file, bool forRawData)
    {
        // load raw data
        int width;
        int height;
        SKPMColor[] rawPixels;
        {
            using FileStream stream = File.OpenRead(file.FullName);
            using SKBitmap bitmap = SKBitmap.Decode(stream);

            if (bitmap is null)
                throw new InvalidDataException($"Failed to load {file.FullName}. This doesn't seem to be a valid PNG image.");

            rawPixels = SKPMColor.PreMultiply(bitmap.Pixels);
            width = bitmap.Width;
            height = bitmap.Height;
        }

        // convert to XNA pixel format
        var pixels = GC.AllocateUninitializedArray<Color>(rawPixels.Length);
        for (int i = 0; i < pixels.Length; i++)
        {
            SKPMColor pixel = rawPixels[i];
            pixels[i] = pixel.Alpha == 0
                ? Color.Transparent
                : new Color(r: pixel.Red, g: pixel.Green, b: pixel.Blue, alpha: pixel.Alpha);
        }

        return new RawTextureData(width, height, pixels);
    }
}
