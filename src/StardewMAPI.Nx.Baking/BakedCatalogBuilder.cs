using System.Text;
using StardewMAPI.Nx.Baking.Internal;
using StardewMAPI.Nx.Proxies;

namespace StardewMAPI.Nx.Baking;

/// <summary>High-level entry points which generate baked catalog files and optionally compile the emitted project.</summary>
public static class BakedCatalogBuilder
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    /// <summary>
    /// Generate the catalog source, project, manifest and optional patch plan and write them to
    /// <see cref="BakingOptions.OutputDirectory"/>. Nothing is written when generation has errors.
    /// </summary>
    /// <param name="options">The baking options.</param>
    /// <param name="cancellationToken">A token to cancel between mods.</param>
    /// <returns>The baking result listing written files and diagnostics.</returns>
    public static BakingResult Generate(BakingOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);

        if (string.IsNullOrWhiteSpace(options.OutputDirectory))
        {
            return new BakingResult
            {
                Success = false,
                Diagnostics =
                [
                    new BakingDiagnostic
                    {
                        Severity = BakingSeverity.Error,
                        Code = "OUTPUT_REQUIRED",
                        Message = "OutputDirectory is required.",
                    },
                ],
            };
        }

        BakedCatalogGenerationResult generation = BakedModCatalogGenerator.Generate(options, cancellationToken);
        if (!generation.Success || generation.Source is null || generation.Manifest is null)
        {
            return new BakingResult
            {
                Success = false,
                OutputDirectory = SafeFullPath(options.OutputDirectory) ?? options.OutputDirectory.Trim(),
                Diagnostics = generation.Diagnostics,
            };
        }

        string outputDirectory = SafeFullPath(options.OutputDirectory) ?? options.OutputDirectory.Trim();
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            Directory.CreateDirectory(outputDirectory);
            var filesWritten = new List<string>();

            string sourcePath = Path.Combine(outputDirectory, BakedCatalogFiles.CatalogSourceFileName);
            File.WriteAllText(sourcePath, generation.Source, Utf8NoBom);
            filesWritten.Add(sourcePath);

            string? apiProxySourcePath = null;
            string? apiProxyReportPath = null;
            if (generation.ApiProxySource is not null)
            {
                apiProxySourcePath = Path.Combine(outputDirectory, BakedCatalogFiles.ApiProxySourceFileName);
                File.WriteAllText(apiProxySourcePath, generation.ApiProxySource, Utf8NoBom);
                filesWritten.Add(apiProxySourcePath);

                if (generation.ApiProxyGeneration is { } proxyGeneration)
                {
                    apiProxyReportPath = Path.Combine(outputDirectory, ApiProxyIntegration.ReportFileName);
                    ApiProxyGenerationResult reportResult = proxyGeneration with
                    {
                        SourcePath = apiProxySourcePath,
                        ReportPath = apiProxyReportPath,
                        FilesWritten = [apiProxySourcePath, apiProxyReportPath],
                    };
                    File.WriteAllText(apiProxyReportPath, ProxiesJson.SerializeGenerationResult(reportResult) + "\n", Utf8NoBom);
                    filesWritten.Add(apiProxyReportPath);
                }
            }

            string? bootstrapSourcePath = null;
            var hostSourcePaths = new List<string>();
            foreach (BakedGeneratedSource bootstrapSource in generation.BootstrapSources)
            {
                string bootstrapPath = Path.Combine(outputDirectory, bootstrapSource.FileName);
                File.WriteAllText(bootstrapPath, bootstrapSource.Content, Utf8NoBom);
                filesWritten.Add(bootstrapPath);
                if (string.Equals(bootstrapSource.FileName, BootstrapIntegration.EntrySourceFileName, StringComparison.Ordinal))
                    bootstrapSourcePath = bootstrapPath;
                else
                    hostSourcePaths.Add(bootstrapPath);
            }

            string projectPath = Path.Combine(outputDirectory, BakedCatalogProjectBuilder.GetProjectFileName(options));
            string projectText = BakedCatalogProjectBuilder.RenderProject(options, generation);
            File.WriteAllText(projectPath, projectText, Utf8NoBom);
            filesWritten.Add(projectPath);

            string? patchPlanPath = null;
            if (generation.PatchPlanJson is not null)
            {
                patchPlanPath = Path.Combine(outputDirectory, BakedCatalogFiles.PatchPlanFileName);
                File.WriteAllText(patchPlanPath, generation.PatchPlanJson + "\n", Utf8NoBom);
                filesWritten.Add(patchPlanPath);
            }

            string manifestPath = Path.Combine(outputDirectory, BakedCatalogFiles.ManifestFileName);
            File.WriteAllText(manifestPath, BakingJson.SerializeManifest(generation.Manifest) + "\n", Utf8NoBom);
            filesWritten.Add(manifestPath);

            return new BakingResult
            {
                Success = true,
                OutputDirectory = outputDirectory,
                FilesWritten = filesWritten,
                Diagnostics = generation.Diagnostics,
                Manifest = generation.Manifest,
                CatalogSourcePath = sourcePath,
                ProjectPath = projectPath,
                ManifestPath = manifestPath,
                PatchPlanPath = patchPlanPath,
                ApiProxySourcePath = apiProxySourcePath,
                ApiProxyReportPath = apiProxyReportPath,
                BootstrapSourcePath = bootstrapSourcePath,
                HostSourcePaths = hostSourcePaths,
            };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            var diagnostics = generation.Diagnostics.ToList();
            diagnostics.Add(new BakingDiagnostic
            {
                Severity = BakingSeverity.Error,
                Code = "OUTPUT_WRITE_FAILED",
                Message = $"Could not write baking output to '{outputDirectory}': {ex.Message}",
            });

            return new BakingResult
            {
                Success = false,
                OutputDirectory = outputDirectory,
                Diagnostics = diagnostics,
            };
        }
    }

    /// <summary>
    /// Generate and write the baking output, then invoke <c>dotnet build</c> on the emitted project when
    /// <see cref="BakingOptions.Compile"/> is set.
    /// </summary>
    /// <param name="options">The baking options.</param>
    /// <param name="cancellationToken">A token to cancel generation and the build process.</param>
    /// <returns>The baking result including the compiled assembly path when compilation succeeded.</returns>
    public static async Task<BakingResult> BuildAsync(BakingOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);

        BakingResult result = Generate(options, cancellationToken);
        if (!result.Success || !options.Compile || result.ProjectPath is null)
            return result;

        cancellationToken.ThrowIfCancellationRequested();
        BakedCatalogCompileResult compile = await BakedCatalogProjectBuilder.CompileAsync(
            result.ProjectPath,
            options.TargetFramework,
            options.ProjectName,
            options.Configuration,
            cancellationToken).ConfigureAwait(false);

        var diagnostics = result.Diagnostics.ToList();
        if (!compile.Success)
        {
            string message = compile.ExitCode == 0
                ? "dotnet build reported success but the expected catalog assembly was not found."
                : $"dotnet build failed with exit code {compile.ExitCode}. See Compile.Output for details.";
            diagnostics.Add(new BakingDiagnostic
            {
                Severity = BakingSeverity.Error,
                Code = "COMPILE_FAILED",
                Message = message,
            });
        }

        return result with
        {
            Success = compile.Success,
            Compile = compile,
            Diagnostics = diagnostics,
        };
    }

    /// <summary>Synchronous convenience wrapper over <see cref="BuildAsync"/>.</summary>
    /// <param name="options">The baking options.</param>
    /// <param name="cancellationToken">A token to cancel generation and the build process.</param>
    /// <returns>The baking result.</returns>
    public static BakingResult Build(BakingOptions options, CancellationToken cancellationToken = default)
        => BuildAsync(options, cancellationToken).GetAwaiter().GetResult();

    private static string? SafeFullPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return null;

        try
        {
            return Path.GetFullPath(path.Trim());
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }
}
