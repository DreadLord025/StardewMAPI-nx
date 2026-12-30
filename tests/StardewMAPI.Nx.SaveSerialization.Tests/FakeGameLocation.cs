// Minimal stand-in for StardewValley.GameLocation so Runtime/SaveJsonParallel.cs is linked into the test project.
namespace StardewValley;

public sealed class GameLocation
{
    public string Name = string.Empty;
}
