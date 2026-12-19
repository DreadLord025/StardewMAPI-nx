using Mono.Cecil;
using StardewMAPI.Nx.Analyzer.Internal;
using StardewMAPI.Nx.Analyzer.Models;

namespace StardewMAPI.Nx.Analyzer;

/// <summary>
/// Static Cecil-based analyzer for SMAPI mod assemblies. Never loads the analyzed
/// assembly into the runtime, and turns malformed/missing inputs into an error report.
/// </summary>
public sealed class ModAnalyzer
{
    /// <summary>Analyze one mod assembly.</summary>
    /// <param name="assemblyPath">Path to the managed DLL to inspect.</param>
    /// <param name="options">Optional analysis options; defaults are used when null.</param>
    /// <param name="cancellationToken">Cancels analysis between metadata/IL scan steps.</param>
    public ModAnalysisReport Analyze(
        string assemblyPath,
        AnalyzerOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(assemblyPath);
        cancellationToken.ThrowIfCancellationRequested();
        options ??= AnalyzerOptions.Default;

        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(assemblyPath);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            var issue = new AnalysisIssue(
                IssueSeverity.Error,
                "INVALID_PATH",
                $"Invalid assembly path '{assemblyPath}': {ex.Message}");
            return CreateFailureReport(assemblyPath, null, null, [issue]);
        }

        if (!File.Exists(fullPath))
        {
            var issue = new AnalysisIssue(
                IssueSeverity.Error,
                "FILE_NOT_FOUND",
                $"Assembly file was not found: '{fullPath}'.");
            return CreateFailureReport(fullPath, null, null, [issue]);
        }

        var issues = new List<AnalysisIssue>();
        ModManifestInfo? manifest = null;
        bool? manifestEntryDllMatches = null;

        try
        {
            if (options.ScanModFolder)
            {
                var manifestResult = FolderManifestReader.TryRead(fullPath, cancellationToken);
                manifest = manifestResult.Manifest;
                manifestEntryDllMatches = manifestResult.EntryDllMatches;
                issues.AddRange(manifestResult.Issues);
            }

            cancellationToken.ThrowIfCancellationRequested();

            using var resolver = new DefaultAssemblyResolver();
            if (options.ResolveDependencies)
            {
                var directory = Path.GetDirectoryName(fullPath);
                if (!string.IsNullOrEmpty(directory))
                {
                    resolver.AddSearchDirectory(directory);
                }
            }

            var readerParameters = new ReaderParameters
            {
                AssemblyResolver = resolver,
                ReadingMode = ReadingMode.Deferred,
                ReadSymbols = false,
                InMemory = true,
            };

            using var assembly = AssemblyDefinition.ReadAssembly(fullPath, readerParameters);
            cancellationToken.ThrowIfCancellationRequested();

            var session = new ModScanSession(
                fullPath,
                assembly,
                options,
                manifest,
                manifestEntryDllMatches,
                issues,
                cancellationToken);
            return session.Scan();
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            issues.Add(new AnalysisIssue(
                IssueSeverity.Error,
                "ANALYSIS_FAILED",
                $"Failed to analyze assembly '{fullPath}': {ex.GetType().Name}: {ex.Message}"));
            return CreateFailureReport(fullPath, manifest, manifestEntryDllMatches, issues);
        }
    }

    private static ModAnalysisReport CreateFailureReport(
        string assemblyPath,
        ModManifestInfo? manifest,
        bool? manifestEntryDllMatches,
        IReadOnlyList<AnalysisIssue> issues)
    {
        var sortedIssues = issues
            .OrderByDescending(issue => issue.Severity)
            .ThenBy(issue => issue.Code, StringComparer.Ordinal)
            .ThenBy(issue => issue.Message, StringComparer.Ordinal)
            .ToList();

        string? assemblyName = null;
        try
        {
            assemblyName = Path.GetFileNameWithoutExtension(assemblyPath);
        }
        catch (ArgumentException)
        {
            // Keep null when the supplied path is not a valid file name.
        }

        return new ModAnalysisReport
        {
            AssemblyPath = assemblyPath,
            AssemblyName = assemblyName,
            CompatibilityLevel = CompatibilityLevel.Unknown,
            Issues = sortedIssues,
            Manifest = manifest,
            ManifestEntryDllMatches = manifestEntryDllMatches,
        };
    }
}
