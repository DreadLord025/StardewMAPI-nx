using Mono.Cecil;
using StardewMAPI.Nx.Analyzer.Internal;
using StardewMAPI.Nx.Analyzer.Models;

namespace StardewMAPI.Nx.Analyzer;

/// <summary>
/// Static Cecil-based analyzer for SMAPI mod assemblies and mod folders. Never loads the analyzed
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
                $"Invalid assembly path '{assemblyPath}': {ex.Message}",
                "Pass a valid path to a managed mod DLL (or a manifest.json to AnalyzeManifest).",
                AnalysisGates.Input);
            return CreateFailureReport(assemblyPath, null, null, [issue]);
        }

        if (!File.Exists(fullPath))
        {
            var issue = new AnalysisIssue(
                IssueSeverity.Error,
                "FILE_NOT_FOUND",
                $"Assembly file was not found: '{fullPath}'.",
                "Check the path; use 'scan <mods-dir>' to discover mod manifests and EntryDll files.",
                AnalysisGates.Input);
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

            var directory = options.ResolveDependencies ? Path.GetDirectoryName(fullPath) : null;
            using var resolver = new ModAssemblyResolver(directory);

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
                $"Failed to analyze assembly '{fullPath}': {ex.GetType().Name}: {ex.Message}",
                "Verify the file is a managed .NET assembly built for SMAPI (net6.0+); corrupt/native DLLs cannot be analyzed.",
                AnalysisGates.Input));
            return CreateFailureReport(fullPath, manifest, manifestEntryDllMatches, issues);
        }
    }

    /// <summary>
    /// Analyze a mod folder from its manifest.json. If the manifest declares <c>EntryDll</c>, the entry
    /// assembly is analyzed (same as <see cref="Analyze"/>); otherwise the folder is classified as a
    /// content pack or asset-only folder and gate-checked without loading any code.
    /// </summary>
    /// <param name="manifestPath">Path to the mod's manifest.json.</param>
    /// <param name="options">Optional analysis options; defaults are used when null.</param>
    /// <param name="cancellationToken">Cancels analysis between steps.</param>
    public ModAnalysisReport AnalyzeManifest(
        string manifestPath,
        AnalyzerOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(manifestPath);
        cancellationToken.ThrowIfCancellationRequested();
        options ??= AnalyzerOptions.Default;

        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(manifestPath);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            var issue = new AnalysisIssue(
                IssueSeverity.Error,
                "INVALID_PATH",
                $"Invalid manifest path '{manifestPath}': {ex.Message}",
                "Pass a valid path to manifest.json.",
                AnalysisGates.Input);
            return CreateFailureReport(manifestPath, null, null, [issue]);
        }

        if (!File.Exists(fullPath))
        {
            var issue = new AnalysisIssue(
                IssueSeverity.Error,
                "FILE_NOT_FOUND",
                $"Manifest file was not found: '{fullPath}'.",
                "Check the path; use 'scan <mods-dir>' to discover mod manifests.",
                AnalysisGates.Input);
            return CreateFailureReport(fullPath, null, null, [issue]);
        }

        var folder = Path.GetDirectoryName(fullPath) ?? string.Empty;
        var folderName = string.IsNullOrEmpty(folder) ? "manifest.json" : Path.GetFileName(folder);
        var (folderInfo, folderIssues) = FolderContentScanner.Scan(folder, cancellationToken);
        var issues = new List<AnalysisIssue>(folderIssues);
        var manifestResult = FolderManifestReader.ReadManifestFile(fullPath, IssueSeverity.Error, cancellationToken);
        issues.AddRange(manifestResult.Issues);
        var manifest = manifestResult.Manifest;

        if (manifest is null)
        {
            var level = issues.Any(issue => issue.Severity == IssueSeverity.Error)
                ? CompatibilityLevel.Red
                : CompatibilityLevel.Amber;
            return CreateReport(fullPath, folderName, null, null, ModKind.Unknown, level, issues, folderInfo);
        }

        if (!string.IsNullOrWhiteSpace(manifest.EntryDll))
        {
            string entryPath;
            try
            {
                entryPath = Path.GetFullPath(Path.Combine(folder, manifest.EntryDll.Trim()));
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
                var invalid = new AnalysisIssue(
                    IssueSeverity.Error,
                    "ENTRY_DLL_INVALID_PATH",
                    $"Manifest EntryDll '{manifest.EntryDll}' is not a valid path: {ex.Message}",
                    "Set EntryDll to a DLL file name inside the mod folder.",
                    AnalysisGates.ModEntry);
                issues.Add(invalid);
                return CreateReport(fullPath, folderName, manifest, null, ModKind.SmapiCodeMod, CompatibilityLevel.Red, issues, folderInfo);
            }

            var root = Path.GetFullPath(folder);
            var rootPrefix = root.EndsWith(Path.DirectorySeparatorChar)
                ? root
                : root + Path.DirectorySeparatorChar;
            if (!entryPath.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase))
            {
                issues.Add(new AnalysisIssue(
                    IssueSeverity.Error,
                    "ENTRY_DLL_OUTSIDE_MOD",
                    $"Manifest EntryDll '{manifest.EntryDll}' resolves outside the mod folder ('{entryPath}').",
                    "Set EntryDll to a DLL inside the mod folder.",
                    AnalysisGates.ModEntry));
                return CreateReport(fullPath, folderName, manifest, null, ModKind.SmapiCodeMod, CompatibilityLevel.Red, issues, folderInfo);
            }

            if (!File.Exists(entryPath))
            {
                issues.Add(new AnalysisIssue(
                    IssueSeverity.Error,
                    "ENTRY_DLL_NOT_FOUND",
                    $"Manifest EntryDll '{manifest.EntryDll}' was not found at '{entryPath}'.",
                    "Ship the EntryDll file named in manifest.json inside the mod folder.",
                    AnalysisGates.ModEntry));
                return CreateReport(
                    entryPath,
                    Path.GetFileNameWithoutExtension(entryPath),
                    manifest,
                    null,
                    ModKind.SmapiCodeMod,
                    CompatibilityLevel.Red,
                    issues,
                    folderInfo);
            }

            return Analyze(entryPath, options, cancellationToken);
        }

        if (!string.IsNullOrWhiteSpace(manifest.ContentPackFor))
        {
            if (ApiNameScanner.IsUnsupportedContentFramework(manifest.ContentPackFor))
            {
                issues.Add(new AnalysisIssue(
                    IssueSeverity.Error,
                    "CONTENT_PACK_FRAMEWORK_UNSUPPORTED",
                    $"Content pack targets '{manifest.ContentPackFor}', which is not supported by the offline no-JIT runtime (runtime content patching is unavailable).",
                    "Remove the Content Patcher/SpaceCore/PyTK content pack or port its content to a supported code mod.",
                    AnalysisGates.Content));
            }
            else
            {
                issues.Add(new AnalysisIssue(
                    IssueSeverity.Warning,
                    "CONTENT_PACK_REQUIRES_FRAMEWORK",
                    $"Content pack for '{manifest.ContentPackFor}'; content packs are catalogued without AOT compilation and require the framework mod to be supported and baked.",
                    $"Verify '{manifest.ContentPackFor}' is supported and included in the baked mod set, or port the content to a code mod.",
                    AnalysisGates.Content));
            }

            var level = issues.Any(issue => issue.Severity == IssueSeverity.Error)
                ? CompatibilityLevel.Red
                : CompatibilityLevel.Amber;
            return CreateReport(fullPath, folderName, manifest, null, ModKind.ContentPack, level, issues, folderInfo);
        }

        issues.Add(new AnalysisIssue(
            IssueSeverity.Warning,
            "ASSET_ONLY_MOD",
            $"Manifest '{fullPath}' declares neither EntryDll nor ContentPackFor; this is an asset/content-only folder with no SMAPI code mod to bake.",
            "If this is a code mod, set EntryDll; if it is a content pack, set ContentPackFor. Asset-only folders are not loaded by SMAPI.",
            AnalysisGates.Content));
        return CreateReport(fullPath, folderName, manifest, null, ModKind.AssetOnly, CompatibilityLevel.Amber, issues, folderInfo);
    }

    private static ModAnalysisReport CreateFailureReport(
        string assemblyPath,
        ModManifestInfo? manifest,
        bool? manifestEntryDllMatches,
        IReadOnlyList<AnalysisIssue> issues) =>
        CreateReport(
            assemblyPath,
            GetSafeAssemblyName(assemblyPath),
            manifest,
            manifestEntryDllMatches,
            ModKind.Unknown,
            CompatibilityLevel.Unknown,
            issues);

    private static ModAnalysisReport CreateReport(
        string assemblyPath,
        string? assemblyName,
        ModManifestInfo? manifest,
        bool? manifestEntryDllMatches,
        ModKind kind,
        CompatibilityLevel level,
        IReadOnlyList<AnalysisIssue> issues,
        ModFolderInfo? folder = null) =>
        new()
        {
            AssemblyPath = assemblyPath,
            AssemblyName = assemblyName,
            CompatibilityLevel = level,
            Kind = kind,
            Folder = folder,
            Issues = IssueOrdering.Sort(issues),
            Manifest = manifest,
            ManifestEntryDllMatches = manifestEntryDllMatches,
        };

    private static string? GetSafeAssemblyName(string assemblyPath)
    {
        try
        {
            return Path.GetFileNameWithoutExtension(assemblyPath);
        }
        catch (ArgumentException)
        {
            return null;
        }
    }
}
