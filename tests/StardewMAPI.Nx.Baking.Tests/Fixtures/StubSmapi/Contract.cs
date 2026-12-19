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

    public interface IModHelper
    {
    }

    public abstract class Mod
    {
        public abstract void Entry(IModHelper helper);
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
}
