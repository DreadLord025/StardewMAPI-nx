using System.Text.Json.Serialization;

namespace StardewMAPI.Nx.Proxies;

/// <summary>One assembly inspected by the GetApi proxy scanner.</summary>
public sealed record ApiScannedAssembly
{
    /// <summary>The simple assembly name (for example <c>NPCMapLocations</c>).</summary>
    public required string AssemblyName { get; init; }

    /// <summary>The full input path of the assembly.</summary>
    public string? Path { get; init; }

    /// <summary>The unique ID from the sibling <c>manifest.json</c> when the assembly is a mod entry DLL.</summary>
    public string? ModUniqueId { get; init; }

    /// <summary>Whether the assembly declares a concrete <c>StardewModdingAPI.Mod</c> entry class.</summary>
    public bool HasModEntryType { get; init; }

    /// <summary>The number of <c>GetApi&lt;T&gt;</c> call sites found in the assembly.</summary>
    public int RequestCount { get; init; }

    /// <summary>The number of provider API exposes (overridden <c>Mod.GetApi</c> methods) found in the assembly.</summary>
    public int ProviderCount { get; init; }
}

/// <summary>One <c>GetApi&lt;T&gt;(string)</c> call site found in a scanned assembly.</summary>
public sealed record ApiRequestInfo
{
    /// <summary>The simple name of the assembly that calls <c>GetApi&lt;T&gt;</c>.</summary>
    public required string ConsumerAssembly { get; init; }

    /// <summary>The consumer mod's unique ID from its sibling <c>manifest.json</c>, when known.</summary>
    public string? ConsumerModUniqueId { get; init; }

    /// <summary>The requested interface in C# display form (for example <c>Ns.IFoo&lt;string&gt;</c>).</summary>
    public required string InterfaceFullName { get; init; }

    /// <summary>The requested interface in metadata full-name form (for example <c>Ns.IFoo`1&lt;System.String&gt;</c>).</summary>
    public string? InterfaceMetadataName { get; init; }

    /// <summary>The requested mod unique ID argument when it is a string literal (or a constant/static string field), else <c>null</c>.</summary>
    public string? RequestedUniqueId { get; init; }

    /// <summary>The declaring call site (<c>Namespace.Type::Method</c>).</summary>
    public string? CallSite { get; init; }

    /// <summary>Whether the requested interface definition was resolved to a public interface.</summary>
    public bool InterfaceResolved { get; init; }

    /// <summary>The simple name of the assembly that declares the resolved interface, when resolved.</summary>
    public string? InterfaceAssembly { get; init; }
}

/// <summary>One mod API expose (an overridden <c>Mod.GetApi</c>) found in a scanned assembly.</summary>
public sealed record ApiProviderInfo
{
    /// <summary>The simple name of the provider assembly.</summary>
    public required string ProviderAssembly { get; init; }

    /// <summary>The provider mod's unique ID from its sibling <c>manifest.json</c>, when known.</summary>
    public string? ProviderModUniqueId { get; init; }

    /// <summary>The provider's <c>Mod</c> entry type full name.</summary>
    public required string EntryType { get; init; }

    /// <summary>The overridden overload: <c>GetApi()</c> or <c>GetApi(IModInfo)</c>.</summary>
    public required string GetApiMethod { get; init; }

    /// <summary>The concrete API implementation types constructed or returned by the override.</summary>
    public IReadOnlyList<string> ApiImplementationTypes { get; init; } = [];

    /// <summary>The public interfaces implemented by the API implementation types, inferred from the override's IL.</summary>
    public IReadOnlyList<string> ApiInterfaces { get; init; } = [];
}

/// <summary>The JSON report emitted by the GetApi proxy scanner (<c>proxies-scan.json</c>).</summary>
public sealed record ApiScanReport
{
    /// <summary>The current schema identifier.</summary>
    public const string CurrentSchema = "stardewmapi-nx.api-proxies-scan/1";

    /// <summary>The schema identifier.</summary>
    public required string Schema { get; init; }

    /// <summary>The scanned assemblies in input order.</summary>
    public IReadOnlyList<ApiScannedAssembly> Assemblies { get; init; } = [];

    /// <summary>The deduplicated <c>GetApi&lt;T&gt;</c> call sites found in the scanned assemblies.</summary>
    public IReadOnlyList<ApiRequestInfo> Requests { get; init; } = [];

    /// <summary>The provider API exposes found in the scanned assemblies.</summary>
    public IReadOnlyList<ApiProviderInfo> Providers { get; init; } = [];

    /// <summary>The diagnostics produced while scanning.</summary>
    public IReadOnlyList<ProxyDiagnostic> Diagnostics { get; init; } = [];

    /// <summary>Whether no error diagnostics were produced.</summary>
    [JsonIgnore]
    public bool Success => !this.Diagnostics.Any(diagnostic => diagnostic.Severity == ProxySeverity.Error);
}

/// <summary>The result of a scan: the JSON report plus the proxy plan derived from it.</summary>
public sealed record ApiScanResult
{
    /// <summary>The scan report.</summary>
    public required ApiScanReport Report { get; init; }

    /// <summary>The proxy generation plan (interfaces resolved to a public shape that can be proxied).</summary>
    public required ApiProxyPlan Plan { get; init; }
}
