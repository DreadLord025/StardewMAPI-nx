namespace SkiaSharp;

/// <summary>Minimal mirror of the SkiaSharp 2.80 types SMAPI's ModContentManager uses (no native calls).</summary>
public struct SKColor
{
    public byte Red;
    public byte Green;
    public byte Blue;
    public byte Alpha;
}

/// <summary>Premultiplied color mirror.</summary>
public struct SKPMColor
{
    public byte Red;
    public byte Green;
    public byte Blue;
    public byte Alpha;

    public static SKPMColor[] PreMultiply(SKColor[] colors)
    {
        var result = new SKPMColor[colors.Length];
        for (int i = 0; i < colors.Length; i++)
        {
            result[i] = new SKPMColor { Red = colors[i].Red, Green = colors[i].Green, Blue = colors[i].Blue, Alpha = colors[i].Alpha };
        }

        return result;
    }
}

/// <summary>Base class matching the <c>Dispose</c> call site SMAPI emits.</summary>
public abstract class SKNativeObject : IDisposable
{
    public virtual void Dispose()
    {
    }
}

/// <summary>Bitmap mirror: <c>Decode</c> always returns <see langword="null"/> (no image decoding in the fixture).</summary>
public sealed class SKBitmap : SKNativeObject
{
    public int Width { get; set; }

    public int Height { get; set; }

    public SKColor[] Pixels { get; set; } = [];

    public static SKBitmap Decode(Stream stream) => null!;
}
