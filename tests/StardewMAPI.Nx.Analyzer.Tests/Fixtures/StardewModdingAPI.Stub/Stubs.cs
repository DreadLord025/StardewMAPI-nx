namespace StardewModdingAPI
{
    public interface IModRegistry
    {
        T? GetApi<T>(string uniqueID)
            where T : class;

        object? GetApi(string uniqueID);
    }

    public interface IModHelper
    {
        IModRegistry ModRegistry { get; }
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
