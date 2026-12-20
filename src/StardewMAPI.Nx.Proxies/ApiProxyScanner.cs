using StardewMAPI.Nx.Proxies.Internal;

namespace StardewMAPI.Nx.Proxies;

/// <summary>Scans assemblies for <c>GetApi&lt;T&gt;(string)</c> call sites and provider API exposes, and builds the proxy plan.</summary>
public static class ApiProxyScanner
{
    /// <summary>Scan the given assemblies and build the scan report and proxy plan.</summary>
    /// <param name="assemblyPaths">The assembly paths to scan (mod entry DLLs or any assembly containing <c>GetApi&lt;T&gt;</c> call sites).</param>
    /// <param name="options">Optional scan options (resolver search directories, generated namespace and registry class name).</param>
    /// <param name="cancellationToken">A token to cancel the scan.</param>
    /// <returns>The scan report and the proxy plan.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="assemblyPaths"/> is <c>null</c>.</exception>
    public static ApiScanResult Scan(IReadOnlyList<string> assemblyPaths, ApiScanOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(assemblyPaths);
        return ProxyAnalysis.Scan(assemblyPaths, options ?? new ApiScanOptions(), cancellationToken);
    }
}
