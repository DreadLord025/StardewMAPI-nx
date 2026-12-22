using System.Collections.Generic;
using StardewValley;

namespace Matrix.SaveCustom;

/// <summary>Custom serializable data class referenced by a modded location (not derived from a game type).</summary>
public class MatrixLocationData
{
    public int Seed;
    public string Label { get; set; } = "none";
    public List<string> Tags { get; set; } = new();
    public Dictionary<string, int> Counters { get; set; } = new();
}

/// <summary>Custom location type: picked up by SaveSerialization generation through DerivedTypes(GameLocation).</summary>
public class MatrixCustomLocation : GameLocation
{
    public MatrixCustomLocation()
        : base()
    {
    }

    public string Marker { get; set; } = "default";
    public int Counter = 3;
    public MatrixLocationData Data { get; set; } = new();
}
