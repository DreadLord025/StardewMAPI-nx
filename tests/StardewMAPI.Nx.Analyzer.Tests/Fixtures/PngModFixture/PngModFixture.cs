using StardewModdingAPI;

namespace PngModFixture;

public sealed class ModEntry : Mod
{
    public override void Entry(IModHelper helper)
    {
        _ = helper.ModContent.Load<Texture2D>("assets/buildings.png");
    }
}
