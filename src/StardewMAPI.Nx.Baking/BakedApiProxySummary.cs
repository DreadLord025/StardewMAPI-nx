using System.Text.Json.Serialization;

namespace StardewMAPI.Nx.Baking;

/// <summary>One generated <c>GetApi&lt;T&gt;</c> interface proxy recorded in <c>baked-catalog.json</c>.</summary>
public sealed record BakedCatalogApiProxyRecord
{
    /// <summary>The proxied interface in C# display form (for example <c>Ns.IModApi</c>).</summary>
    [JsonPropertyName("interface")]
    public required string Interface { get; init; }

    /// <summary>The proxied interface as a global-qualified C# type expression (for example <c>global::Ns.IModApi</c>).</summary>
    [JsonPropertyName("interfaceType")]
    public required string InterfaceType { get; init; }

    /// <summary>The full name of the generated proxy class.</summary>
    [JsonPropertyName("proxyType")]
    public required string ProxyType { get; init; }

    /// <summary>The simple name of the assembly that declares the interface.</summary>
    [JsonPropertyName("declaringAssembly")]
    public required string DeclaringAssembly { get; init; }

    /// <summary>The consumer assemblies that request the interface (sorted ordinal).</summary>
    [JsonPropertyName("requestedBy")]
    public IReadOnlyList<string> RequestedBy { get; init; } = [];

    /// <summary>The requested mod unique IDs associated with the interface (sorted ordinal).</summary>
    [JsonPropertyName("requestedUniqueIds")]
    public IReadOnlyList<string> RequestedUniqueIds { get; init; } = [];

    /// <summary>The number of interface members the generated proxy implements.</summary>
    [JsonPropertyName("memberCount")]
    public int MemberCount { get; init; }
}

/// <summary>Summary of the generated <c>GetApi&lt;T&gt;</c> interface proxy files recorded in <c>baked-catalog.json</c>.</summary>
public sealed record BakedCatalogApiProxySummary
{
    /// <summary>The manifest-relative path of the generated proxy source file (<c>GeneratedApiProxies.g.cs</c>).</summary>
    [JsonPropertyName("sourceFile")]
    public string SourceFile { get; init; } = string.Empty;

    /// <summary>The manifest-relative path of the generated proxy report (<c>api-proxies.json</c>).</summary>
    [JsonPropertyName("reportFile")]
    public string ReportFile { get; init; } = string.Empty;

    /// <summary>The namespace of the generated proxy code.</summary>
    [JsonPropertyName("namespace")]
    public string Namespace { get; init; } = string.Empty;

    /// <summary>The name of the generated <c>IBakedProxyProvider</c> registration class.</summary>
    [JsonPropertyName("registryClass")]
    public string RegistryClass { get; init; } = string.Empty;

    /// <summary>The number of <c>GetApi&lt;T&gt;</c> call sites found across the scanned assemblies.</summary>
    [JsonPropertyName("requestCount")]
    public int RequestCount { get; init; }

    /// <summary>The generated proxies, sorted ordinal by interface display name.</summary>
    [JsonPropertyName("interfaces")]
    public IReadOnlyList<BakedCatalogApiProxyRecord> Interfaces { get; init; } = [];

    /// <summary>The lowercase SHA-256 hash of the generated proxy source bytes (<c>GeneratedApiProxies.g.cs</c>), when proxies were generated.</summary>
    [JsonPropertyName("sourceHash")]
    public string? SourceHash { get; init; }
}
