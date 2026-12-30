using StardewModdingAPI;

namespace FixtureModProtectedInternal;

public class Outer
{
    protected internal class ModEntry : Mod
    {
        public ModEntry()
        {
        }

        public override void Entry(IModHelper helper)
        {
        }
    }
}
