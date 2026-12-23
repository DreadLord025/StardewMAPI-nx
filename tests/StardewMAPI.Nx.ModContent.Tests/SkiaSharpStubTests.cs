using System.Reflection;
using Microsoft.Xna.Framework;
using SkiaSharp;
using Xunit;

namespace StardewMAPI.Nx.ModContent.Tests;

/// <summary>
/// Exercises the managed SkiaSharp compatibility stub (assembly identity SkiaSharp 2.80.0.0) against the
/// exact member shapes StardewUI's AssetPreloader.PreloadTextureData IL references, and checks that the
/// SKBitmap.Decode -> Pixels -> SKPMColor.PreMultiply path matches ModContent's premultiplied decode.
/// </summary>
public sealed class SkiaSharpStubTests
{
    private static readonly (byte R, byte G, byte B, byte A)[] Source =
    [
        (255, 0, 0, 255), (200, 100, 50, 128), (10, 20, 30, 0),
        (254, 254, 254, 254), (1, 2, 3, 1), (0, 255, 0, 64),
    ];

    private static byte[] EncodeSamplePng()
    {
        var image = new PngTestImage
        {
            Width = 3,
            Height = 2,
            ColorType = 6,
            BitDepth = 8,
            Samples = (x, y) =>
            {
                var p = Source[(y * 3) + x];
                return [p.R, p.G, p.B, p.A];
            },
        };
        return PngTestEncoder.Encode(image);
    }

    [Fact]
    public void AssemblyIdentity_IsSkiaSharp2800()
    {
        AssemblyName name = typeof(SKBitmap).Assembly.GetName();
        Assert.Equal("SkiaSharp", name.Name);
        Assert.Equal(new Version(2, 80, 0, 0), name.Version);
    }

    [Fact]
    public void MemberShapes_MatchStardewUiIlReferences()
    {
        Assert.True(typeof(SKBitmap).IsClass);
        Assert.True(typeof(SKColor).IsValueType);
        Assert.True(typeof(SKPMColor).IsValueType);
        Assert.True(typeof(IDisposable).IsAssignableFrom(typeof(SKBitmap)));

        MethodInfo decode = typeof(SKBitmap).GetMethod(
            "Decode",
            BindingFlags.Public | BindingFlags.Static,
            binder: null,
            [typeof(byte[])],
            modifiers: null)!;
        Assert.NotNull(decode);
        Assert.Equal(typeof(SKBitmap), decode.ReturnType);

        PropertyInfo pixels = typeof(SKBitmap).GetProperty("Pixels", BindingFlags.Public | BindingFlags.Instance)!;
        Assert.NotNull(pixels);
        Assert.Equal(typeof(SKColor[]), pixels.PropertyType);
        Assert.NotNull(pixels.GetGetMethod());

        Assert.Equal(typeof(int), typeof(SKBitmap).GetProperty("Width")!.PropertyType);
        Assert.Equal(typeof(int), typeof(SKBitmap).GetProperty("Height")!.PropertyType);

        MethodInfo preMultiply = typeof(SKPMColor).GetMethod(
            "PreMultiply",
            BindingFlags.Public | BindingFlags.Static,
            binder: null,
            [typeof(SKColor[])],
            modifiers: null)!;
        Assert.NotNull(preMultiply);
        Assert.Equal(typeof(SKPMColor[]), preMultiply.ReturnType);

        foreach (string channel in new[] { "Red", "Green", "Blue", "Alpha" })
        {
            PropertyInfo property = typeof(SKPMColor).GetProperty(channel, BindingFlags.Public | BindingFlags.Instance)!;
            Assert.NotNull(property);
            Assert.Equal(typeof(byte), property.PropertyType);
            Assert.NotNull(property.GetGetMethod());
        }
    }

    [Fact]
    public void Decode_AndPreMultiply_MatchModContentPixels()
    {
        byte[] png = EncodeSamplePng();

        SKBitmap bitmap = SKBitmap.Decode(png)!;

        Assert.NotNull(bitmap);
        Assert.Equal(3, bitmap.Width);
        Assert.Equal(2, bitmap.Height);
        SKColor[] pixels = bitmap.Pixels;
        Assert.Equal(6, pixels.Length);
        for (int i = 0; i < Source.Length; i++)
        {
            Assert.Equal(Source[i].R, pixels[i].Red);
            Assert.Equal(Source[i].G, pixels[i].Green);
            Assert.Equal(Source[i].B, pixels[i].Blue);
            Assert.Equal(Source[i].A, pixels[i].Alpha);
        }

        SKPMColor[] premultiplied = SKPMColor.PreMultiply(pixels);
        Color[] expected = ModContentImages.DecodePng(png, out _, out _);
        Assert.Equal(expected.Length, premultiplied.Length);
        for (int i = 0; i < expected.Length; i++)
        {
            SKPMColor actual = premultiplied[i];
            if (actual.Alpha == 0)
            {
                // StardewUI's PreloadTextureData emits Color.Transparent when Alpha == 0.
                Assert.Equal(expected[i], Color.Transparent);
            }
            else
            {
                Assert.Equal(expected[i].R, actual.Red);
                Assert.Equal(expected[i].G, actual.Green);
                Assert.Equal(expected[i].B, actual.Blue);
                Assert.Equal(expected[i].A, actual.Alpha);
            }
        }

        bitmap.Dispose();
    }

    [Fact]
    public void Decode_Stream_MatchesByteArray()
    {
        byte[] png = EncodeSamplePng();
        using var stream = new MemoryStream(png);

        SKBitmap bitmap = SKBitmap.Decode(stream)!;

        Assert.NotNull(bitmap);
        Assert.Equal(SKBitmap.Decode(png)!.Pixels, bitmap.Pixels);
    }

    [Fact]
    public void Decode_InvalidData_ReturnsNull()
    {
        Assert.Null(SKBitmap.Decode(Array.Empty<byte>()));
        Assert.Null(SKBitmap.Decode([1, 2, 3, 4]));
        Assert.Null(SKBitmap.Decode((byte[])null!));
    }
}
