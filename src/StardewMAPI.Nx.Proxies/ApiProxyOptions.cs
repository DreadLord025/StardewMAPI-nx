using System.Text.Json.Serialization;

namespace StardewMAPI.Nx.Proxies;

/// <summary>Options for <see cref="ApiProxyScanner.Scan"/>.</summary>
public sealed record ApiScanOptions
{
    /// <summary>Additional directories searched when resolving referenced assemblies (including interface definitions).</summary>
    public IReadOnlyList<string> SearchDirectories { get; init; } = [];

    /// <summary>The namespace of the generated proxy code (default <c>StardewMAPI.Nx.Baked</c>).</summary>
    public string Namespace { get; init; } = "StardewMAPI.Nx.Baked";

    /// <summary>The name of the generated <c>IBakedProxyProvider</c> registration class (default <c>GeneratedApiProxyRegistry</c>).</summary>
    public string RegistryClassName { get; init; } = "GeneratedApiProxyRegistry";
}

/// <summary>Options for <see cref="ApiProxyBuilder.GenerateAsync"/>.</summary>
public sealed record ApiProxyGenerationOptions
{
    /// <summary>The input assembly paths (mod entry DLLs or any assemblies with <c>GetApi&lt;T&gt;</c> call sites) to scan.</summary>
    public IReadOnlyList<string> AssemblyPaths { get; init; } = [];

    /// <summary>The output directory for <c>GeneratedApiProxies.g.cs</c> and <c>api-proxies.json</c>.</summary>
    public string? OutputDirectory { get; init; }

    /// <summary>Additional directories searched when resolving referenced assemblies (including interface definitions).</summary>
    public IReadOnlyList<string> SearchDirectories { get; init; } = [];

    /// <summary>The namespace of the generated proxy code (default <c>StardewMAPI.Nx.Baked</c>).</summary>
    public string Namespace { get; init; } = "StardewMAPI.Nx.Baked";

    /// <summary>The name of the generated <c>IBakedProxyProvider</c> registration class (default <c>GeneratedApiProxyRegistry</c>).</summary>
    public string RegistryClassName { get; init; } = "GeneratedApiProxyRegistry";
}

/// <summary>The result of generating proxies from a scan: source text, plan, report and diagnostics.</summary>
public sealed record ApiProxyGenerationResult
{
    /// <summary>The current schema identifier of the generation result JSON (<c>api-proxies.json</c>).</summary>
    public const string CurrentSchema = "stardewmapi-nx.api-proxies/1";

    /// <summary>The schema identifier.</summary>
    public required string Schema { get; init; }

    /// <summary>Whether generation succeeded (no error diagnostics and, for the builder, files were written).</summary>
    public required bool Success { get; init; }

    /// <summary>The generated C# source text (<c>GeneratedApiProxies.g.cs</c>), or <c>null</c> when generation failed.</summary>
    [JsonIgnore]
    public string? Source { get; init; }

    /// <summary>The scan report.</summary>
    public required ApiScanReport Report { get; init; }

    /// <summary>The proxy plan.</summary>
    public required ApiProxyPlan Plan { get; init; }

    /// <summary>The diagnostics produced while scanning and generating.</summary>
    public IReadOnlyList<ProxyDiagnostic> Diagnostics { get; init; } = [];

    /// <summary>The files written by the builder, when files were written.</summary>
    public IReadOnlyList<string> FilesWritten { get; init; } = [];

    /// <summary>The path of the written <c>GeneratedApiProxies.g.cs</c>, when written.</summary>
    public string? SourcePath { get; init; }

    /// <summary>The path of the written <c>api-proxies.json</c>, when written.</summary>
    public string? ReportPath { get; init; }
}
