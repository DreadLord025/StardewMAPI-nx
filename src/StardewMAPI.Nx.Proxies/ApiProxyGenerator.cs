using StardewMAPI.Nx.Proxies.Internal;

namespace StardewMAPI.Nx.Proxies;

/// <summary>Renders the deterministic C# proxy source (<c>GeneratedApiProxies.g.cs</c>) from a proxy plan.</summary>
public static class ApiProxyGenerator
{
    /// <summary>Generate the proxy source text from a scan result.</summary>
    /// <param name="scan">The scan result produced by <see cref="ApiProxyScanner.Scan"/>.</param>
    /// <param name="allowPartial">
    /// When <c>true</c>, proxy source is still emitted for every healthy planned interface even when some
    /// interfaces produced error diagnostics (the broken interfaces are already absent from the plan).
    /// </param>
    /// <returns>The generation result; <see cref="ApiProxyGenerationResult.Source"/> is <c>null</c> when the scan reported errors and <paramref name="allowPartial"/> is <c>false</c>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="scan"/> is <c>null</c>.</exception>
    public static ApiProxyGenerationResult Generate(ApiScanResult scan, bool allowPartial = false)
    {
        ArgumentNullException.ThrowIfNull(scan);

        IReadOnlyList<ProxyDiagnostic> diagnostics = scan.Report.Diagnostics;
        bool hasErrors = diagnostics.Any(diagnostic => diagnostic.Severity == ProxySeverity.Error);
        bool success = allowPartial || !hasErrors;
        // ProxySourceWriter templates are C# raw string literals, so on a Windows checkout with core.autocrlf=true
        // they contain CRLF and the generated source would too. Normalize to LF so the output is byte-identical
        // across platforms (the determinism test asserts no "\r\n").
        string? source = success ? ProxySourceWriter.Write(scan.Plan).Replace("\r\n", "\n") : null;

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
