using System.Text.Json.Serialization;
using StardewMAPI.Nx.Core;

namespace StardewMAPI.Nx.Baking;

/// <summary>One dependency entry of a mod manifest baked into the catalog.</summary>
/// <param name="UniqueID">The unique ID of the required or optional dependency.</param>
/// <param name="MinimumVersion">The minimum required semantic version, if any.</param>
/// <param name="IsRequired">Whether the dependency must be installed.</param>
public sealed record BakedModDependency(string UniqueID, string? MinimumVersion = null, bool IsRequired = true);

/// <summary>An optional build-time generated interface proxy registration emitted by the catalog.</summary>
/// <remarks>
/// The emitted factory calls <c>new ProxyType(instance, sourceModId, targetModId)</c>, so the proxy type
/// must expose a constructor taking <c>(object instance, string sourceModId, string targetModId)</c>.
/// Proxy generation itself is a later milestone; this list lets an external generator feed results in.
/// </remarks>
public sealed record BakedProxyRegistration
{
    /// <summary>The full name of the public interface implemented by the proxy (for example <c>Some.Namespace.IModApi</c>).</summary>
    public required string InterfaceType { get; init; }

    /// <summary>The full name of the generated proxy class.</summary>
    public required string ProxyType { get; init; }
}

/// <summary>A mod (assembly mod or content pack) described by its manifest data and entry DLL information.</summary>
public sealed record BakedModSpec
{
    /// <summary>The unique mod ID (<c>UniqueID</c> in <c>manifest.json</c>).</summary>
    public string UniqueID { get; init; } = string.Empty;

    /// <summary>The mod display name.</summary>
    public string Name { get; init; } = string.Empty;

    /// <summary>The mod author's name.</summary>
    public string Author { get; init; } = string.Empty;

    /// <summary>The mod version string (parseable as a semantic version).</summary>
    public string Version { get; init; } = string.Empty;

    /// <summary>The mod description, if any.</summary>
    public string? Description { get; init; }

    /// <summary>The build-time mod directory (source folder); used to resolve <see cref="EntryDll"/> when <see cref="EntryDllPath"/> is omitted.</summary>
    public string? Directory { get; init; }

    /// <summary>The build-time path of the mod's <c>manifest.json</c>, if known.</summary>
    public string? ManifestPath { get; init; }

    /// <summary>The manifest <c>EntryDll</c> value (relative path inside the mod directory), or <c>null</c> for a content pack.</summary>
    public string? EntryDll { get; init; }

    /// <summary>The absolute path of the entry DLL, if known; derived from <see cref="Directory"/> and <see cref="EntryDll"/> otherwise.</summary>
    public string? EntryDllPath { get; init; }

    /// <summary>An explicit full name of the <c>Mod</c> entry type, bypassing assembly scanning when the type is already known.</summary>
    public string? EntryType { get; init; }

    /// <summary>The minimum SMAPI version required by the mod, if any.</summary>
    public string? MinimumApiVersion { get; init; }

    /// <summary>The minimum game version required by the mod, if any.</summary>
    public string? MinimumGameVersion { get; init; }

    /// <summary>The unique ID of the framework mod that reads this content pack, or <c>null</c> for an assembly mod.</summary>
    public string? ContentPackFor { get; init; }

    /// <summary>The minimum version of <see cref="ContentPackFor"/> required by the content pack, if any.</summary>
    public string? ContentPackForMinimumVersion { get; init; }

    /// <summary>The mod's declared dependencies in manifest order.</summary>
    public IReadOnlyList<BakedModDependency> Dependencies { get; init; } = [];

    /// <summary>The manifest update keys, if any.</summary>
    public IReadOnlyList<string> UpdateKeys { get; init; } = [];

    /// <summary>Non-standard manifest keys (SMAPI <c>IManifest.ExtraFields</c>, e.g. mod-defined capability flags).</summary>
    public IReadOnlyDictionary<string, System.Text.Json.JsonElement> ExtraFields { get; init; } =
        BakedCatalogModRecord.EmptyExtraFields;

    /// <summary>An explicit host (SD card) directory for this mod; derived from the host mods root and folder name when omitted.</summary>
    public string? HostDirectory { get; init; }

    /// <summary>Whether this spec describes a content pack (it declares <c>ContentPackFor</c> and no entry DLL).</summary>
    [JsonIgnore]
    public bool IsContentPack => !string.IsNullOrWhiteSpace(this.ContentPackFor);

    /// <summary>Create a spec from a parsed manifest and optional directory/entry-DLL/type information.</summary>
    /// <param name="manifest">The parsed manifest.</param>
    /// <param name="directory">The build-time mod directory, if known.</param>
    /// <param name="entryDllPath">The build-time entry DLL path, if known.</param>
    /// <param name="entryType">An explicit entry type full name, if known.</param>
    /// <param name="hostDirectory">An explicit host directory, if any.</param>
    /// <returns>The new spec.</returns>
    public static BakedModSpec FromManifest(
        ModManifest manifest,
        string? directory = null,
        string? entryDllPath = null,
        string? entryType = null,
        string? hostDirectory = null)
    {
        ArgumentNullException.ThrowIfNull(manifest);

        return new BakedModSpec
        {
            UniqueID = manifest.UniqueID,
            Name = manifest.Name,
            Author = manifest.Author,
            Version = manifest.Version,
            Description = manifest.Description,
            Directory = directory,
            ManifestPath = directory is null ? null : Path.Combine(directory, "manifest.json"),
            EntryDll = manifest.EntryDll,
            EntryDllPath = entryDllPath,
            EntryType = entryType,
            MinimumApiVersion = manifest.MinimumApiVersion,
            MinimumGameVersion = manifest.MinimumGameVersion,
            ContentPackFor = manifest.ContentPackFor?.UniqueID,
            ContentPackForMinimumVersion = manifest.ContentPackFor?.MinimumVersion,
            Dependencies = manifest.Dependencies
                .Select(dependency => new BakedModDependency(dependency.UniqueID, dependency.MinimumVersion, dependency.IsRequired))
                .ToArray(),
            UpdateKeys = manifest.UpdateKeys.ToArray(),
            ExtraFields = manifest.ExtraFields,
            HostDirectory = hostDirectory,
        };
    }

    /// <summary>Create a spec from a discovery candidate, preserving the parsed manifest details.</summary>
    /// <param name="candidate">A valid candidate returned by <see cref="ModDiscovery"/>.</param>
    /// <param name="hostDirectory">An explicit host directory, if any.</param>
    /// <returns>The new spec.</returns>
    /// <exception cref="ArgumentException">The candidate has no parsed manifest.</exception>
    public static BakedModSpec FromCandidate(ModCandidate candidate, string? hostDirectory = null)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        var manifest = candidate.Manifest
            ?? throw new ArgumentException("The candidate has no parsed manifest.", nameof(candidate));

        var spec = FromManifest(manifest, candidate.Directory, candidate.DllPath, entryType: null, hostDirectory);
        return spec with { ManifestPath = candidate.ManifestPath };
    }

    /// <summary>
    /// Create a spec from a loaded-mod entry (lossy convenience: dependency minimum versions and
    /// required flags are not present on <see cref="LoadedModInfo"/>, so dependencies are treated as
    /// required with no minimum version; prefer <see cref="FromCandidate"/> when candidates are available).
    /// </summary>
    /// <param name="mod">A loaded mod entry from a <see cref="ModSetReport"/>.</param>
    /// <param name="hostDirectory">An explicit host directory, if any.</param>
    /// <returns>The new spec.</returns>
    public static BakedModSpec FromLoadedMod(LoadedModInfo mod, string? hostDirectory = null)
    {
        ArgumentNullException.ThrowIfNull(mod);

        var isContentPack = mod.Kind == ModKind.ContentPack;
        string? contentPackFor = isContentPack && mod.Dependencies.Count > 0 ? mod.Dependencies[0] : null;
        var dependencies = isContentPack
            ? mod.Dependencies.Skip(1).Select(id => new BakedModDependency(id)).ToArray()
            : mod.Dependencies.Select(id => new BakedModDependency(id)).ToArray();

        return new BakedModSpec
        {
            UniqueID = mod.UniqueID,
            Name = mod.Name,
            Author = mod.Author,
            Version = mod.Version,
            Description = mod.Description,
            Directory = string.IsNullOrWhiteSpace(mod.Directory) ? null : mod.Directory,
            ManifestPath = string.IsNullOrWhiteSpace(mod.ManifestPath) ? null : mod.ManifestPath,
            EntryDll = mod.EntryDll,
            EntryDllPath = mod.DllPath,
            ContentPackFor = contentPackFor,
            Dependencies = dependencies,
            HostDirectory = hostDirectory,
        };
    }
}
