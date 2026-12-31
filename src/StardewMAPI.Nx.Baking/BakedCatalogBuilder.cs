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

        string outputDirectory = Path.TrimEndingDirectorySeparator(SafeFullPath(options.OutputDirectory) ?? options.OutputDirectory.Trim());
        string parentDirectory = Path.GetDirectoryName(outputDirectory) ?? ".";
        string stagingDirectory = outputDirectory + ".staging-" + Guid.NewGuid().ToString("N");
        string? backupDirectory = null;
        bool committed = false;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            Directory.CreateDirectory(parentDirectory);
            Directory.CreateDirectory(stagingDirectory);
            var stagedRelativeFiles = new List<string>();

            // Catalog source.
            WriteStaged(BakedCatalogFiles.CatalogSourceFileName, generation.Source);
            stagedRelativeFiles.Add(BakedCatalogFiles.CatalogSourceFileName);

            // Optional generated API proxies + report.
            if (generation.ApiProxySource is not null)
            {
                WriteStaged(BakedCatalogFiles.ApiProxySourceFileName, generation.ApiProxySource);
                stagedRelativeFiles.Add(BakedCatalogFiles.ApiProxySourceFileName);

                if (generation.ApiProxyGeneration is { } proxyGeneration)
                {
                    ApiProxyGenerationResult reportResult = proxyGeneration with
                    {
                        SourcePath = Path.Combine(outputDirectory, BakedCatalogFiles.ApiProxySourceFileName),
                        ReportPath = Path.Combine(outputDirectory, ApiProxyIntegration.ReportFileName),
                        FilesWritten =
                        [
                            Path.Combine(outputDirectory, BakedCatalogFiles.ApiProxySourceFileName),
                            Path.Combine(outputDirectory, ApiProxyIntegration.ReportFileName),
                        ],
                    };
                    WriteStaged(ApiProxyIntegration.ReportFileName, ProxiesJson.SerializeGenerationResult(reportResult) + "\n");
                    stagedRelativeFiles.Add(ApiProxyIntegration.ReportFileName);
                }
            }

            // Optional bootstrap + embedded host sources.
            foreach (BakedGeneratedSource bootstrapSource in generation.BootstrapSources)
            {
                WriteStaged(bootstrapSource.FileName, bootstrapSource.Content);
                stagedRelativeFiles.Add(bootstrapSource.FileName);
            }

            string projectFileName = BakedCatalogProjectBuilder.GetProjectFileName(options);
            string projectText = BakedCatalogProjectBuilder.RenderProject(options, generation);
            WriteStaged(projectFileName, projectText);
            stagedRelativeFiles.Add(projectFileName);

            if (generation.PatchPlanJson is not null)
            {
                WriteStaged(BakedCatalogFiles.PatchPlanFileName, generation.PatchPlanJson + "\n");
                stagedRelativeFiles.Add(BakedCatalogFiles.PatchPlanFileName);
            }

            WriteStaged(BakedCatalogFiles.ManifestFileName, BakingJson.SerializeManifest(generation.Manifest) + "\n");
            stagedRelativeFiles.Add(BakedCatalogFiles.ManifestFileName);

            cancellationToken.ThrowIfCancellationRequested();

            // Commit the staging directory by swapping it into place, so a successful bake contains exactly the
            // files listed in generatedFiles (stale proxy/bootstrap/patch-plan/bin artifacts are removed) and a
            // failed write leaves the previous output untouched. The per-output lock serializes concurrent
            // in-process commits so two bakes cannot race on the same output directory.
            lock (GetCommitLock(outputDirectory))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (Directory.Exists(outputDirectory))
                {
                    backupDirectory = outputDirectory + ".old-" + Guid.NewGuid().ToString("N");
                    Directory.Move(outputDirectory, backupDirectory);
                }

                try
                {
                    Directory.Move(stagingDirectory, outputDirectory);
                    committed = true;
                }
                catch
                {
                    if (backupDirectory is not null)
                    {
                        if (!Directory.Exists(outputDirectory))
                        {
                            try
                            {
                                Directory.Move(backupDirectory, outputDirectory);
                                backupDirectory = null;
                            }
                            catch
                            {
                                // Best effort restore; the .old directory is cleaned up in finally below.
                            }
                        }
                        else
                        {
                            try { Directory.Delete(backupDirectory, recursive: true); } catch { /* best effort cleanup */ }
                            backupDirectory = null;
                        }
                    }

                    throw;
                }

                if (backupDirectory is not null)
                {
                    try { Directory.Delete(backupDirectory, recursive: true); } catch { /* best effort cleanup */ }
                    backupDirectory = null;
                }
            }

            var filesWritten = stagedRelativeFiles.Select(name => Path.Combine(outputDirectory, name)).ToList();
            string sourcePath = Path.Combine(outputDirectory, BakedCatalogFiles.CatalogSourceFileName);
            string projectPath = Path.Combine(outputDirectory, projectFileName);
            string manifestPath = Path.Combine(outputDirectory, BakedCatalogFiles.ManifestFileName);
            string? apiProxySourcePath = generation.ApiProxySource is not null
                ? Path.Combine(outputDirectory, BakedCatalogFiles.ApiProxySourceFileName)
                : null;
            string? apiProxyReportPath = generation.ApiProxySource is not null && generation.ApiProxyGeneration is not null
                ? Path.Combine(outputDirectory, ApiProxyIntegration.ReportFileName)
                : null;
            string? bootstrapSourcePath = null;
            var hostSourcePaths = new List<string>();
            foreach (BakedGeneratedSource bootstrapSource in generation.BootstrapSources)
            {
                string path = Path.Combine(outputDirectory, bootstrapSource.FileName);
                if (string.Equals(bootstrapSource.FileName, BootstrapIntegration.EntrySourceFileName, StringComparison.Ordinal))
                    bootstrapSourcePath = path;
                else
                    hostSourcePaths.Add(path);
            }

            string? patchPlanPath = generation.PatchPlanJson is not null
                ? Path.Combine(outputDirectory, BakedCatalogFiles.PatchPlanFileName)
                : null;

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
                PublicizedFiles = generation.PublicizedFiles,
            };

            void WriteStaged(string fileName, string content)
            {
                string path = Path.Combine(stagingDirectory, fileName);
                string? directory = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(directory))
                    Directory.CreateDirectory(directory);
                File.WriteAllText(path, content, Utf8NoBom);
            }
        }
        catch (OperationCanceledException)
        {
            CleanupStaging();
            BakedModCatalogGenerator.RestorePublicized(generation.PublicizedFiles);
            throw;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            CleanupStaging();
            BakedModCatalogGenerator.RestorePublicized(generation.PublicizedFiles);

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
        finally
        {
            if (!committed)
                CleanupStaging();
        }

        void CleanupStaging()
        {
            try
            {
                if (Directory.Exists(stagingDirectory))
                    Directory.Delete(stagingDirectory, recursive: true);
            }
            catch (Exception cleanupEx) when (cleanupEx is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
            {
                // Best-effort staging cleanup.
            }
        }
    }

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, object> CommitLocks =
        new(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);

    private static object GetCommitLock(string outputDirectory) => CommitLocks.GetOrAdd(outputDirectory, static _ => new object());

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

        BakedCatalogCompileResult compile;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            compile = await BakedCatalogProjectBuilder.CompileAsync(
                result.ProjectPath,
                options.TargetFramework,
                options.ProjectName,
                options.Configuration,
                cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            BakedModCatalogGenerator.RestorePublicized(result.PublicizedFiles);
            throw;
        }

        var diagnostics = result.Diagnostics.ToList();
        if (!compile.Success)
        {
            // A failed build must not leave the source mod DLLs publicized in place.
            BakedModCatalogGenerator.RestorePublicized(result.PublicizedFiles);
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
