using StardewMAPI.Nx.Proxies.Internal;

namespace StardewMAPI.Nx.Proxies;

/// <summary>Renders the deterministic C# proxy source (<c>GeneratedApiProxies.g.cs</c>) from a proxy plan.</summary>
public static class ApiProxyGenerator
{
    /// <summary>Generate the proxy source text from a scan result.</summary>
    /// <param name="scan">The scan result produced by <see cref="ApiProxyScanner.Scan"/>.</param>
    /// <returns>The generation result; <see cref="ApiProxyGenerationResult.Source"/> is <c>null</c> when the scan reported errors.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="scan"/> is <c>null</c>.</exception>
    public static ApiProxyGenerationResult Generate(ApiScanResult scan)
    {
        ArgumentNullException.ThrowIfNull(scan);

        IReadOnlyList<ProxyDiagnostic> diagnostics = scan.Report.Diagnostics;
        bool success = !diagnostics.Any(diagnostic => diagnostic.Severity == ProxySeverity.Error);
        string? source = success ? ProxySourceWriter.Write(scan.Plan) : null;

        return new ApiProxyGenerationResult
        {
            Schema = ApiProxyGenerationResult.CurrentSchema,
            Success = success,
            Source = source,
            Report = scan.Report,
            Plan = scan.Plan,
            Diagnostics = diagnostics,
        };
    }
}
