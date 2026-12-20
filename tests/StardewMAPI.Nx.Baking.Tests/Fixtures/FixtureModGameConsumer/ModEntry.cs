using StardewModdingAPI;

namespace StardewValley.Menus
{
    /// <summary>A stand-in for a game menu type so proxy generation exercises Stardew Valley assembly references.</summary>
    public sealed class FakeMenu
    {
    }
}

namespace FixtureGameConsumer
{
    /// <summary>A game-typed API interface (the member type namespace mirrors BetterGameMenu's IClickableMenu usage).</summary>
    public interface IGameMenuApi
    {
        StardewValley.Menus.FakeMenu Wrap(StardewValley.Menus.FakeMenu menu);
    }

    public sealed class ModEntry : Mod
    {
        public override void Entry(IModHelper helper)
        {
            IGameMenuApi? api = helper.ModRegistry.GetApi<IGameMenuApi>("fixture.gamemenu");
            _ = api;
        }
    }
}
