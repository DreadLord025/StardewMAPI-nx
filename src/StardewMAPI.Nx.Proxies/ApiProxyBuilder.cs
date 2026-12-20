using System.Text;
using StardewMAPI.Nx.Proxies.Internal;

namespace StardewMAPI.Nx.Proxies;

/// <summary>Scans assemblies and writes <c>GeneratedApiProxies.g.cs</c> plus <c>api-proxies.json</c> to an output directory.</summary>
public static class ApiProxyBuilder
{
    /// <summary>Scan the configured assemblies, generate the proxy source and write the output files.</summary>
    /// <param name="options">The generation options.</param>
    /// <param name="cancellationToken">A token to cancel scanning and file writes.</param>
    /// <returns>The generation result including the written file paths.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="options"/> is <c>null</c>.</exception>
    public static async Task<ApiProxyGenerationResult> GenerateAsync(ApiProxyGenerationOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);

        if (options.AssemblyPaths.Count == 0)
            return FailedEmpty(options, "NO_ASSEMBLIES", "No input assemblies were supplied.");
        if (string.IsNullOrWhiteSpace(options.OutputDirectory))
            return FailedEmpty(options, "OUTPUT_REQUIRED", "An output directory is required.");

        var scanOptions = new ApiScanOptions
        {
            SearchDirectories = options.SearchDirectories,
            Namespace = options.Namespace,
            RegistryClassName = options.RegistryClassName,
        };

        ApiScanResult scan = ProxyAnalysis.Scan(options.AssemblyPaths, scanOptions, cancellationToken);
        ApiProxyGenerationResult generated = ApiProxyGenerator.Generate(scan);
        if (!generated.Success || generated.Source is null)
            return generated;

        string outputDirectory;
        try
        {
            outputDirectory = Path.GetFullPath(options.OutputDirectory);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return AddOutputError(generated, $"Output directory '{options.OutputDirectory}' is invalid: {ex.Message}");
        }

        string sourcePath = Path.Combine(outputDirectory, ProxyFiles.GeneratedSourceFileName);
        string reportPath = Path.Combine(outputDirectory, ProxyFiles.ReportFileName);

        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            Directory.CreateDirectory(outputDirectory);
            await File.WriteAllTextAsync(sourcePath, generated.Source, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), cancellationToken).ConfigureAwait(false);

            ApiProxyGenerationResult withFiles = generated with
            {
                SourcePath = sourcePath,
                ReportPath = reportPath,
                FilesWritten = [sourcePath, reportPath],
            };

            string json = ProxiesJson.SerializeGenerationResult(withFiles) + "\n";
            await File.WriteAllTextAsync(reportPath, json, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), cancellationToken).ConfigureAwait(false);
            return withFiles;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return AddOutputError(generated, $"Couldn't write the generated proxy files to '{outputDirectory}': {ex.Message}");
        }
    }

    /// <summary>Synchronous wrapper for <see cref="GenerateAsync"/>.</summary>
    /// <param name="options">The generation options.</param>
    /// <param name="cancellationToken">A token to cancel scanning and file writes.</param>
    /// <returns>The generation result including the written file paths.</returns>
    public static ApiProxyGenerationResult Generate(ApiProxyGenerationOptions options, CancellationToken cancellationToken = default)
        => GenerateAsync(options, cancellationToken).GetAwaiter().GetResult();

    private static ApiProxyGenerationResult FailedEmpty(ApiProxyGenerationOptions options, string code, string message)
    {
        var diagnostic = new ProxyDiagnostic { Severity = ProxySeverity.Error, Code = code, Message = message };
        var report = new ApiScanReport
        {
            Schema = ApiScanReport.CurrentSchema,
            Diagnostics = [diagnostic],
        };
        var plan = new ApiProxyPlan
        {
            Schema = ApiProxyPlan.CurrentSchema,
            Namespace = options.Namespace,
            RegistryClassName = options.RegistryClassName,
        };
        return new ApiProxyGenerationResult
        {
            Schema = ApiProxyGenerationResult.CurrentSchema,
            Success = false,
            Report = report,
            Plan = plan,
            Diagnostics = [diagnostic],
        };
    }

    private static ApiProxyGenerationResult AddOutputError(ApiProxyGenerationResult result, string message)
    {
        var diagnostic = new ProxyDiagnostic { Severity = ProxySeverity.Error, Code = "OUTPUT_WRITE_FAILED", Message = message };
        return result with
        {
            Success = false,
            Diagnostics = [.. result.Diagnostics, diagnostic],
        };
    }
}
