using Microsoft.Xna.Framework;

namespace StardewMAPI.Nx.ModContent;

/// <summary>Stub of the compiled managed PNG helper used as the --mod-content-images fixture.</summary>
public static class ModContentImages
{
    /// <summary>Counts how many times <see cref="LoadRawImageData"/> was invoked in this process.</summary>
    public static int Calls;

    /// <summary>
    /// Returns deterministic pixels derived from the file text length: width = length, height = 3,
    /// pixel i = Color(length + i, i * 2, 7, 255).
    /// </summary>
    public static Color[] LoadRawImageData(FileInfo file, out int width, out int height)
    {
        Calls++;
        int length = File.ReadAllText(file.FullName).Length;
        width = length;
        height = 3;
        var pixels = new Color[length * 3];
        for (int i = 0; i < pixels.Length; i++)
        {
            pixels[i] = new Color((byte)(length + i), (byte)(i * 2), 7, 255);
        }

        return pixels;
    }
}
