// Minimal stub of the SMAPI 4.5.2 no-JIT contract for baking tests.
// Signatures mirror the fork sources:
//   external/Switch-Smapi/upstream/SMAPI/src/SMAPI/Hosting/IBakedModCatalog.cs
//   external/Switch-Smapi/upstream/SMAPI/src/SMAPI/Hosting/BakedApiProxyRegistry.cs
//   external/Switch-Smapi/upstream/SMAPI/src/SMAPI.Toolkit.CoreInterfaces/*.cs
//   external/Switch-Smapi/upstream/SMAPI/src/SMAPI.Toolkit/Serialization/Models/Manifest*.cs
//   external/Switch-Smapi/upstream/SMAPI/src/SMAPI/SemanticVersion.cs

namespace StardewModdingAPI
{
    public interface ISemanticVersion
    {
        int MajorVersion { get; }

        int MinorVersion { get; }

        int PatchVersion { get; }

        string? PrereleaseTag { get; }

        string? BuildMetadata { get; }

        string ToString();
    }

    public class SemanticVersion : ISemanticVersion
    {
        public SemanticVersion(string version)
        {
            if (version is null)
                throw new ArgumentNullException(nameof(version));

            string text = version.Trim();
            string? build = null;
            int plus = text.IndexOf('+');
            if (plus >= 0)
            {
                build = text[(plus + 1)..];
                text = text[..plus];
            }

            string? prerelease = null;
            int dash = text.IndexOf('-');
            if (dash >= 0)
            {
                prerelease = text[(dash + 1)..];
                text = text[..dash];
            }

            string[] parts = text.Split('.');
            if (parts.Length != 3
                || !int.TryParse(parts[0], out int major)
                || !int.TryParse(parts[1], out int minor)
                || !int.TryParse(parts[2], out int patch))
            {
                throw new FormatException($"The version '{version}' is not a valid semantic version.");
            }

            this.MajorVersion = major;
            this.MinorVersion = minor;
            this.PatchVersion = patch;
            this.PrereleaseTag = string.IsNullOrEmpty(prerelease) ? null : prerelease;
            this.BuildMetadata = string.IsNullOrEmpty(build) ? null : build;
        }

        public SemanticVersion(int majorVersion, int minorVersion, int patchVersion, string? prereleaseTag = null, string? buildMetadata = null)
        {
            this.MajorVersion = majorVersion;
            this.MinorVersion = minorVersion;
            this.PatchVersion = patchVersion;
            this.PrereleaseTag = prereleaseTag;
            this.BuildMetadata = buildMetadata;
        }

        public int MajorVersion { get; }

        public int MinorVersion { get; }

        public int PatchVersion { get; }

        public string? PrereleaseTag { get; }

        public string? BuildMetadata { get; }

        public override string ToString()
        {
            string text = $"{this.MajorVersion}.{this.MinorVersion}.{this.PatchVersion}";
            if (this.PrereleaseTag is not null)
                text += "-" + this.PrereleaseTag;
            if (this.BuildMetadata is not null)
                text += "+" + this.BuildMetadata;
            return text;
        }
    }

    public interface IManifestContentPackFor
    {
        string UniqueID { get; }

        ISemanticVersion? MinimumVersion { get; }
    }

    public interface IManifestDependency
    {
        string UniqueID { get; }

        ISemanticVersion? MinimumVersion { get; }

        bool IsRequired { get; }
    }

    public interface IManifest
    {
        string Name { get; }

        string Description { get; }

        string Author { get; }

        ISemanticVersion Version { get; }

        ISemanticVersion? MinimumApiVersion { get; }

        ISemanticVersion? MinimumGameVersion { get; }

        string UniqueID { get; }

        string? EntryDll { get; }

        IManifestContentPackFor? ContentPackFor { get; }

        IManifestDependency[] Dependencies { get; }

        string[] UpdateKeys { get; }

        IDictionary<string, object> ExtraFields { get; }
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

    public enum LogLevel
    {
        Trace,
        Debug,
        Info,
        Warn,
        Error,
        Alert,
    }

    public interface IMonitor
    {
        void Log(string message, LogLevel level);
    }
}

namespace StardewModdingAPI.Framework.Reflection
{
    using StardewModdingAPI;
    using StardewModdingAPI.Hosting;

    public interface IInterfaceProxyFactory
    {
        TInterface CreateProxy<TInterface>(object instance, string sourceModId, string targetModId)
            where TInterface : class;
    }

    /// <summary>Mirror of the fork's no-JIT proxy factory: direct cast, then <see cref="BakedApiProxyRegistry"/>, else warn and return null.</summary>
    public sealed class NoJitInterfaceProxyFactory : IInterfaceProxyFactory
    {
        private readonly IMonitor _monitor;

        public NoJitInterfaceProxyFactory(IMonitor monitor)
        {
            ArgumentNullException.ThrowIfNull(monitor);
            this._monitor = monitor;
        }

        public TInterface CreateProxy<TInterface>(object instance, string sourceModId, string targetModId)
            where TInterface : class
        {
            ArgumentNullException.ThrowIfNull(instance);

            if (instance is TInterface direct)
                return direct;

            if (BakedApiProxyRegistry.TryCreate(instance, sourceModId, targetModId, out TInterface? proxy))
                return proxy!;

            this._monitor.Log(
                $"Can't map the API from mod '{targetModId}' to interface '{typeof(TInterface).FullName}' for mod '{sourceModId}': no baked proxy was generated for that interface and runtime proxy generation is disabled in this no-JIT build.",
                LogLevel.Warn);
            return null!;
        }
    }
}

namespace StardewModdingAPI.Toolkit.Serialization.Models
{
    using StardewModdingAPI;

    public class Manifest : IManifest
    {
        public Manifest(
            string uniqueId,
            string name,
            string author,
            string description,
            ISemanticVersion version,
            ISemanticVersion? minimumApiVersion,
            ISemanticVersion? minimumGameVersion,
            string? entryDll,
            IManifestContentPackFor? contentPackFor,
            IManifestDependency[]? dependencies,
            string[]? updateKeys)
        {
            this.UniqueID = uniqueId;
            this.Name = name;
            this.Author = author;
            this.Description = description;
            this.Version = version;
            this.MinimumApiVersion = minimumApiVersion;
            this.MinimumGameVersion = minimumGameVersion;
            this.EntryDll = entryDll;
            this.ContentPackFor = contentPackFor;
            this.Dependencies = dependencies ?? [];
            this.UpdateKeys = updateKeys ?? [];
        }

        public string Name { get; }

        public string Description { get; }

        public string Author { get; }

        public ISemanticVersion Version { get; }

        public ISemanticVersion? MinimumApiVersion { get; }

        public ISemanticVersion? MinimumGameVersion { get; }

        public string UniqueID { get; }

        public string? EntryDll { get; }

        public IManifestContentPackFor? ContentPackFor { get; }

        public IManifestDependency[] Dependencies { get; }

        public string[] UpdateKeys { get; }

        public IDictionary<string, object> ExtraFields { get; } = new Dictionary<string, object>();
    }

    public class ManifestContentPackFor : IManifestContentPackFor
    {
        public ManifestContentPackFor(string uniqueId, ISemanticVersion? minimumVersion)
        {
            this.UniqueID = uniqueId;
            this.MinimumVersion = minimumVersion;
        }

        public string UniqueID { get; }

        public ISemanticVersion? MinimumVersion { get; }
    }

    public class ManifestDependency : IManifestDependency
    {
        public ManifestDependency(string uniqueId, string? minimumVersion, bool required = true)
            : this(uniqueId, minimumVersion is null ? null : new SemanticVersion(minimumVersion), required)
        {
        }

        public ManifestDependency(string uniqueId, ISemanticVersion? minimumVersion, bool required = true)
        {
            this.UniqueID = uniqueId;
            this.MinimumVersion = minimumVersion;
            this.IsRequired = required;
        }

        public string UniqueID { get; }

        public ISemanticVersion? MinimumVersion { get; }

        public bool IsRequired { get; }
    }
}

namespace StardewModdingAPI.Hosting
{
    using StardewModdingAPI;

    public sealed record BakedModEntry(IManifest Manifest, string DirectoryPath, Type? ModType)
    {
        public string UniqueId => this.Manifest.UniqueID;

        public bool IsContentPack => this.ModType is null;
    }

    public interface IBakedModCatalog
    {
        IReadOnlyList<BakedModEntry> Mods { get; }
    }

    public interface IBakedHarmonyPlanProvider
    {
        string HarmonyPlanJson { get; }
    }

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

    // Mirror of the fork's Hosting/IPlatformHost.cs (without the optional
    // MonoGame GamePadState/Rumble hooks, which are unused by the Switch host).
    public interface IPlatformHost
    {
        string GamePath { get; }

        string ContentPath { get; }

        string InternalFilesPath { get; }

        string DataPath { get; }

        string LogDir { get; }

        string ModsPath { get; }

        string SavesPath { get; }

        bool WriteToConsole => false;

        bool ListenForConsoleInput => false;

        Action<string>? LogSink => null;

        void Exit(int exitCode)
        {
        }
    }

    // Mirror of the fork's Hosting/EmbeddedEntry.cs, with a recording hook so
    // tests can verify the generated bootstrap's Main wiring without SMAPI/game.
    public static class EmbeddedEntry
    {
        public static Action<IPlatformHost, IBakedModCatalog>? OnRun { get; set; }

        public static int RunCount { get; private set; }

        public static IPlatformHost? LastHost { get; private set; }

        public static IBakedModCatalog? LastCatalog { get; private set; }

        public static void Run(IPlatformHost host, IBakedModCatalog catalog)
        {
            ArgumentNullException.ThrowIfNull(host);
            ArgumentNullException.ThrowIfNull(catalog);

            LastHost = host;
            LastCatalog = catalog;
            RunCount++;
            OnRun?.Invoke(host, catalog);
        }

        public static void Reset()
        {
            OnRun = null;
            RunCount = 0;
            LastHost = null;
            LastCatalog = null;
        }
    }
}
