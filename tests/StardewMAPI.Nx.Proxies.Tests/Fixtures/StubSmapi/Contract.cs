// Minimal stub of the SMAPI 4.5.2 no-JIT contract for GetApi proxy tests.
// Signatures mirror the fork sources:
//   external/Switch-Smapi/upstream/SMAPI/src/SMAPI/Hosting/BakedApiProxyRegistry.cs
//   external/Switch-Smapi/upstream/SMAPI/src/SMAPI/Hosting/IBakedModCatalog.cs (IBakedProxyProvider)
//   external/Switch-Smapi/upstream/SMAPI/src/SMAPI/{Mod,IMod,IModRegistry,IModHelper}.cs

namespace StardewModdingAPI
{
    public interface IManifest
    {
        string UniqueID { get; }

        string Name { get; }
    }

    public interface IModInfo
    {
        IManifest Manifest { get; }
    }

    public interface IMod
    {
        void Entry(IModHelper helper);

        object? GetApi();

        object? GetApi(IModInfo mod);
    }

    public abstract class Mod : IMod
    {
        public abstract void Entry(IModHelper helper);

        public virtual object? GetApi() => null;

        public virtual object? GetApi(IModInfo mod) => null;
    }

    public interface IModRegistry
    {
        TInterface? GetApi<TInterface>(string uniqueID)
            where TInterface : class;
    }

    public interface IModHelper
    {
        IModRegistry ModRegistry { get; }
    }
}

namespace StardewModdingAPI.Hosting
{
    public interface IBakedProxyProvider
    {
        void RegisterInterfaceProxies();
    }

    public static class BakedApiProxyRegistry
    {
        private static readonly object Sync = new();
        private static readonly Dictionary<Type, Func<object, string, string, object?>> Factories = new();

        public static int Count
        {
            get
            {
                lock (Sync)
                    return Factories.Count;
            }
        }

        public static void Register(Type interfaceType, Func<object, string, string, object?> factory)
        {
            ArgumentNullException.ThrowIfNull(interfaceType);
            ArgumentNullException.ThrowIfNull(factory);
            if (!interfaceType.IsInterface)
                throw new ArgumentException($"The type '{interfaceType.FullName}' must be an interface.", nameof(interfaceType));

            lock (Sync)
                Factories[interfaceType] = factory;
        }

        public static bool TryCreate<TInterface>(object instance, string sourceModId, string targetModId, out TInterface? proxy)
            where TInterface : class
        {
            ArgumentNullException.ThrowIfNull(instance);

            Func<object, string, string, object?>? factory;
            lock (Sync)
                Factories.TryGetValue(typeof(TInterface), out factory);

            if (factory is not null)
            {
                proxy = factory(instance, sourceModId, targetModId) as TInterface;
                return proxy is not null;
            }

            proxy = null;
            return false;
        }

        public static void Clear()
        {
            lock (Sync)
                Factories.Clear();
        }
    }
}
