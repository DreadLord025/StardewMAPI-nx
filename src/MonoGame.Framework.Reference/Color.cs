namespace Microsoft.Xna.Framework;

/// <summary>Reference-only mirror of the MonoGame <c>Color</c> layout (packed RGBA bytes) for builds without the compat DLL.</summary>
public struct Color : IEquatable<Color>
{
    public Color(byte r, byte g, byte b, byte alpha)
    {
        R = r;
        G = g;
        B = b;
        A = alpha;
    }

    public Color(byte r, byte g, byte b)
        : this(r, g, b, 255)
    {
    }

    public byte R { get; set; }

    public byte G { get; set; }

    public byte B { get; set; }

    public byte A { get; set; }

    public static Color Transparent => new(0, 0, 0, 0);

    public static Color White => new(255, 255, 255, 255);

    public bool Equals(Color other) => R == other.R && G == other.G && B == other.B && A == other.A;

    public override bool Equals(object? obj) => obj is Color other && Equals(other);

    public override int GetHashCode() => HashCode.Combine(R, G, B, A);

    public override string ToString() => $"[{R},{G},{B},{A}]";

    public static bool operator ==(Color left, Color right) => left.Equals(right);

    public static bool operator !=(Color left, Color right) => !left.Equals(right);
}
