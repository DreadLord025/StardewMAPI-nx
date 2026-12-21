using Microsoft.Xna.Framework;

namespace StardewModdingAPI;

/// <summary>Stub mirror of SMAPI's public <c>IRawTextureData</c>.</summary>
public interface IRawTextureData
{
    int Width { get; }

    int Height { get; }

    Color[] Data { get; }
}
