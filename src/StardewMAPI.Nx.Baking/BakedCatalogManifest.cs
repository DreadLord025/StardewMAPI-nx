using System.Text.Json.Serialization;

namespace StardewMAPI.Nx.Baking;

/// <summary>One baked mod recorded in <c>baked-catalog.json</c>.</summary>
public sealed record BakedCatalogModRecord
{
    /// <summary>Shared empty extra-fields map so records without extra fields compare equal by value.</summary>
    public static readonly IReadOnlyDictionary<string, System.Text.Json.JsonElement> EmptyExtraFields =
        new System.Collections.ObjectModel.ReadOnlyDictionary<string, System.Text.Json.JsonElement>(new Dictionary<string, System.Text.Json.JsonElement>());

    /// <summary>The mod's unique ID.</summary>
    [JsonPropertyName("uniqueId")]
    public required string UniqueID { get; init; }

    /// <summary>The mod display name.</summary>
    [JsonPropertyName("name")]
    public required string Name { get; init; }

    /// <summary>The normalized mod version.</summary>
    [JsonPropertyName("version")]
    public required string Version { get; init; }

    /// <summary>The build-time mod directory (source path).</summary>
    [JsonPropertyName("directory")]
    public string Directory { get; init; } = string.Empty;

    /// <summary>The host (SD card) directory passed to SMAPI as <c>BakedModEntry.DirectoryPath</c>.</summary>
    [JsonPropertyName("hostDirectory")]
    public required string HostDirectory { get; init; }

    /// <summary>Whether the entry is a content pack (no entry type).</summary>
    [JsonPropertyName("isContentPack")]
    public bool IsContentPack { get; init; }

    /// <summary>The resolved C# full name of the <c>Mod</c> entry type, or <c>null</c> for content packs.</summary>
    [JsonPropertyName("entryType")]
    public string? EntryType { get; init; }

    /// <summary>The simple name of the assembly containing the entry type, or <c>null</c> for content packs.</summary>
    [JsonPropertyName("assemblyName")]
    public string? AssemblyName { get; init; }

    /// <summary>The manifest <c>EntryDll</c> value, or <c>null</c> for content packs.</summary>
    [JsonPropertyName("entryDll")]
    public string? EntryDll { get; init; }

    /// <summary>The lowercase SHA-256 hash of the entry DLL bytes, or <c>null</c> for content packs.</summary>
    [JsonPropertyName("hash")]
    public string? Hash { get; init; }

    /// <summary>The content pack target unique ID, or <c>null</c> for assembly mods.</summary>
    [JsonPropertyName("contentPackFor")]
    public string? ContentPackFor { get; init; }
}

/// <summary>Executable bootstrap entry point information recorded in <c>baked-catalog.json</c> when the bootstrap was emitted.</summary>
public sealed record BakedCatalogBootstrapRecord
{
    /// <summary>The full name of the generated bootstrap entry type (for example <c>StardewMAPI.Nx.Baked.BakedModBootstrap</c>).</summary>
    [JsonPropertyName("entryType")]
    public required string EntryType { get; init; }

    /// <summary>The name of the generated entry point method (<c>Main</c>).</summary>
    [JsonPropertyName("entryPoint")]
    public required string EntryPoint { get; init; }

    /// <summary>The <c>aot_config.ini</c> <c>default_assembly</c> value for the compiled catalog assembly (for example <c>/BakedMods.dll</c>).</summary>
    [JsonPropertyName("defaultAssembly")]
    public required string DefaultAssembly { get; init; }

    /// <summary>The manifest-relative path of the generated bootstrap source file (<c>BakedModBootstrap.g.cs</c>).</summary>
    [JsonPropertyName("entrySourceFile")]
    public required string EntrySourceFile { get; init; }

    /// <summary>The manifest-relative paths of the generated host source files compiled into the same assembly.</summary>
    [JsonPropertyName("hostSources")]
    public IReadOnlyList<string> HostSources { get; init; } = [];
}

/// <summary>The serializable manifest of generated baked-catalog files (<c>baked-catalog.json</c>).</summary>
public sealed record BakedCatalogManifest
{
    /// <summary>The current manifest schema identifier.</summary>
    public const string CurrentSchema = "stardewmapi-nx.baked-catalog/1";

    /// <summary>The manifest schema identifier.</summary>
    [JsonPropertyName("schema")]
    public string Schema { get; init; } = CurrentSchema;

    /// <summary>The namespace of the generated catalog class.</summary>
    [JsonPropertyName("namespace")]
    public string Namespace { get; init; } = string.Empty;

    /// <summary>The name of the generated catalog class.</summary>
    [JsonPropertyName("catalogClass")]
    public string CatalogClass { get; init; } = string.Empty;

    /// <summary>The baked mods in bake-time load order.</summary>
    [JsonPropertyName("mods")]
    public IReadOnlyList<BakedCatalogModRecord> Mods { get; init; } = [];

    /// <summary>The manifest-relative path of the copied patch plan (<c>patch-plan.json</c>), or <c>null</c> when none was supplied.</summary>
    [JsonPropertyName("patchPlanPath")]
    public string? PatchPlanPath { get; init; }

    /// <summary>The number of Harmony patch plan entries embedded in the catalog.</summary>
    [JsonPropertyName("patchPlanEntryCount")]
    public int PatchPlanEntryCount { get; init; }

    /// <summary>The generated <c>GetApi&lt;T&gt;</c> interface proxy summary, or <c>null</c> when no proxies were generated.</summary>
    [JsonPropertyName("apiProxies")]
    public BakedCatalogApiProxySummary? ApiProxies { get; init; }

    /// <summary>The executable bootstrap entry point information, or <c>null</c> when <see cref="BakingOptions.EnableBootstrap"/> was <c>false</c>.</summary>
    [JsonPropertyName("bootstrap")]
    public BakedCatalogBootstrapRecord? Bootstrap { get; init; }

    /// <summary>The manifest-relative paths of the generated files, in write order.</summary>
    [JsonPropertyName("generatedFiles")]
    public IReadOnlyList<string> GeneratedFiles { get; init; } = [];
}
