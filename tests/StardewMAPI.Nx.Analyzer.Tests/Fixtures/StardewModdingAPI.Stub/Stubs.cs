namespace StardewModdingAPI
{
    public interface IModRegistry
    {
        T? GetApi<T>(string uniqueID)
            where T : class;

        object? GetApi(string uniqueID);
    }

    public interface IModContentHelper
    {
        T Load<T>(string relativePath)
            where T : notnull;
    }

    // Fixture-only stand-in for Microsoft.Xna.Framework.Graphics.Texture2D.
    public sealed class Texture2D
    {
    }

    public interface IModHelper
    {
        IModRegistry ModRegistry { get; }

        IModContentHelper ModContent { get; }
    }

    public abstract class Mod
    {
        public abstract void Entry(IModHelper helper);
    }
}

namespace SwitchSMAPI.Framework
{
    public interface IModHelper
    {
    }

    public abstract class Mod
    {
        public abstract void Entry(IModHelper helper);
    }
}
