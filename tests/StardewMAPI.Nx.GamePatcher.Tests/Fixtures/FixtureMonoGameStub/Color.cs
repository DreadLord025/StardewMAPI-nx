using System.Runtime.CompilerServices;

namespace Microsoft.Xna.Framework;

/// <summary>Stub mirror of <c>Microsoft.Xna.Framework.Color</c> (XNA packed RGBA byte order) for GamePatcher fixtures.</summary>
public struct Color : IEquatable<Color>
{
    public Color(byte r, byte g, byte b, byte alpha)
    {
        R = r;
        G = g;
        B = b;
        A = alpha;
    }

    public byte R { get; set; }

    public byte G { get; set; }

    public byte B { get; set; }

    public byte A { get; set; }

    public static Color Transparent => new(0, 0, 0, 0);

    public bool Equals(Color other) => R == other.R && G == other.G && B == other.B && A == other.A;

    public override bool Equals(object? obj) => obj is Color other && Equals(other);

    public override int GetHashCode() => HashCode.Combine(R, G, B, A);

    public override string ToString() => $"[{R},{G},{B},{A}]";

    public static bool operator ==(Color left, Color right) => left.Equals(right);

    public static bool operator !=(Color left, Color right) => !left.Equals(right);
}
