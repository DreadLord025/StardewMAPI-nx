using StardewValley;

namespace Matrix.Nested.Helper;

/// <summary>Custom location living in a nested libs/ DLL of a mod folder (SaveSerialization --mods-dir must scan nested DLLs).</summary>
public class NestedCustomLocation : GameLocation
{
    public NestedCustomLocation()
        : base()
    {
    }

    public string NestedTag { get; set; } = "nested";
}
