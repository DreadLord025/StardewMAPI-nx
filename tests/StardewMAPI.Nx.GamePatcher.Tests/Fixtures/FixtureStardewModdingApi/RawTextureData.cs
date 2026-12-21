using Microsoft.Xna.Framework;

namespace StardewModdingAPI.Framework.Content;

/// <summary>Stub mirror of SMAPI's internal <c>RawTextureData</c> record.</summary>
internal record RawTextureData(int Width, int Height, Color[] Data) : IRawTextureData;
