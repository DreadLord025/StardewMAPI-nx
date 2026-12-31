using System.Text.Json;

namespace StardewMAPI.Nx.Gui.Core;

public enum ModVerdict
{
    Pass,
    Warn,
    Fail,
}

public sealed record ModScanEntry(string Name, string Version, string Author, ModVerdict Verdict, string Reason, string Directory = "");

/// <summary>
/// Result of scanning a mods folder. <see cref="FromCliAnalysis"/> is true when the per-mod
/// verdicts come from the CLI's <c>mods validate --json</c> report (manifest, dependency and
/// assembly compatibility); otherwise they come from the lightweight manifest check.
/// </summary>
public sealed record ModScanResult(string ModsDir, IReadOnlyList<ModScanEntry> Mods, string? Error = null, bool FromCliAnalysis = false)
{
    public int PassCount => Mods.Count(static mod => mod.Verdict == ModVerdict.Pass);

    public int WarnCount => Mods.Count(static mod => mod.Verdict == ModVerdict.Warn);

    public int FailCount => Mods.Count(static mod => mod.Verdict == ModVerdict.Fail);

    public string SummaryLine()
    {
        if (Error is not null)
        {
            return "mods scan: " + Error;
        }

        if (Mods.Count == 0)
        {
            return $"mods scan: no mods found in {ModsDir} (each mod needs its own folder with manifest.json)";
        }

        var source = FromCliAnalysis ? "CLI analysis" : "manifest check";
        return $"mods scan ({source}): found {Mods.Count} mod(s) in {ModsDir} — {PassCount} ok, {WarnCount} warn, {FailCount} unsupported";
    }

    public IReadOnlyList<string> FormatLogLines()
    {
        var lines = new List<string> { SummaryLine() };
        if (Error is not null)
        {
            return lines;
        }

        foreach (var mod in Mods)
        {
            var version = mod.Version.Length > 0 ? " " + mod.Version : string.Empty;
            var author = mod.Author.Length > 0 ? " by " + mod.Author : string.Empty;
            lines.Add($"  {VerdictLabel(mod.Verdict)}  {mod.Name}{version}{author} — {mod.Reason}");
        }

        return lines;
    }

    private static string VerdictLabel(ModVerdict verdict) => verdict switch
    {
        ModVerdict.Pass => "Pass",
        ModVerdict.Warn => "Warn",
        _ => "Fail",
    };
}

/// <summary>
/// Scans a mods folder for SMAPI mods. <see cref="ScanWithCli"/> runs the repository's CLI
/// (<c>mods validate --mods &lt;dir&gt; --json -</c>) to get the real compatibility verdicts and
/// falls back to the manifest check (<see cref="Scan"/>) when the CLI is missing or fails.
/// </summary>
public static class ModScanner
{
    private const string ManifestFileName = "manifest.json";
    private const int CliScanTimeoutMs = 180000;
    private const int MaxDiscoverDepth = 32;

    private static readonly JsonDocumentOptions DocumentOptions = new()
    {
        CommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    /// <summary>Finds mod folders (a manifest.json at the root, in a direct child or in a nested/grouped subfolder).</summary>
    public static IReadOnlyList<string> FindModDirectories(string? modsDir, ISystemProbe probe, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(probe);
        cancellationToken.ThrowIfCancellationRequested();
        var root = PathUtil.NormalizeInput(modsDir);
        if (root.Length == 0 || !probe.DirectoryExists(root))
        {
            return [];
        }

        var results = new List<string>();
        var visited = new HashSet<string>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        Discover(root, isRoot: true, depth: 0, results, probe, visited, cancellationToken);
        return results;
    }

    /// <summary>True when <paramref name="modsDir"/> contains at least one manifest.json (root, direct child or nested/grouped folder).</summary>
    public static bool HasAnyMod(string? modsDir, ISystemProbe probe, CancellationToken cancellationToken = default) =>
        FindModDirectories(modsDir, probe, cancellationToken).Count > 0;

    /// <summary>Lightweight manifest scan (no CLI or assembly analysis required).</summary>
    public static ModScanResult Scan(string? modsDir, ISystemProbe probe, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(probe);
        cancellationToken.ThrowIfCancellationRequested();
        var root = PathUtil.NormalizeInput(modsDir);
        if (root.Length == 0)
        {
            return new ModScanResult(root, [], "no mods folder selected");
        }

        if (!probe.DirectoryExists(root))
        {
            return new ModScanResult(root, [], $"folder not found: {root}");
        }

        var modDirectories = new List<string>();
        var visited = new HashSet<string>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        Discover(root, isRoot: true, depth: 0, modDirectories, probe, visited, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();

        var mods = modDirectories
            .Select(dir => ScanMod(dir, probe))
            .OrderBy(mod => mod.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(mod => mod.Name, StringComparer.Ordinal)
            .ToList();
        return new ModScanResult(root, mods);
    }

    /// <summary>
    /// Scans <paramref name="modsDir"/> with the CLI's <c>mods validate --json</c> report when
    /// <paramref name="cliDll"/> exists, enriching each mod with name, version, author and a
    /// Pass/Warn/Fail compatibility verdict. Falls back to <see cref="Scan"/> on any failure.
    /// </summary>
    public static ModScanResult ScanWithCli(string? modsDir, string? cliDll, ISystemProbe probe, int timeoutMs = CliScanTimeoutMs, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(probe);
        cancellationToken.ThrowIfCancellationRequested();
        var manifestResult = Scan(modsDir, probe, cancellationToken);
        if (manifestResult.Error is not null || string.IsNullOrWhiteSpace(cliDll) || !probe.FileExists(cliDll))
        {
            return manifestResult;
        }

        var invocation = CliLocator.ResolveInvocation(cliDll);
        var run = probe.Run(
            invocation.FileName,
            invocation.WithArguments(["mods", "validate", "--mods", manifestResult.ModsDir, "--json", "-"]),
            timeoutMs,
            cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        if (!run.Started || string.IsNullOrWhiteSpace(run.StandardOutput))
        {
            return manifestResult;
        }

        try
        {
            return ParseCliValidate(manifestResult, run.StandardOutput);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or KeyNotFoundException or FormatException)
        {
            return manifestResult;
        }
    }

    private static ModScanResult ParseCliValidate(ModScanResult manifestResult, string json)
    {
        using var document = JsonDocument.Parse(json, DocumentOptions);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object || !TryGetProperty(root, "Mods", out var modsReport) || modsReport.ValueKind != JsonValueKind.Object)
        {
            return manifestResult;
        }

        var manifests = manifestResult.Mods
            .Select(static mod => (Key: NormalizePath(mod.Directory), Mod: mod))
            .Where(static pair => pair.Key.Length > 0)
            .GroupBy(static pair => pair.Key, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(static group => group.Key, static group => group.First().Mod, StringComparer.OrdinalIgnoreCase);

        var analysesByPath = new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);
        var analysesByName = new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);
        if (TryGetProperty(root, "Analysis", out var analysis) && analysis.ValueKind == JsonValueKind.Object
            && TryGetProperty(analysis, "Mods", out var analysisMods) && analysisMods.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in analysisMods.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                var path = NormalizePath(GetString(item, "AssemblyPath"));
                if (path.Length > 0)
                {
                    analysesByPath[path] = item;
                }

                var name = GetString(item, "Name");
                if (name.Length > 0)
                {
                    analysesByName[name] = item;
                }
            }
        }

        var entries = new List<ModScanEntry>();
        AddLoaded(entries, modsReport, "LoadedMods", isContentPack: false, manifests, analysesByPath, analysesByName);
        AddLoaded(entries, modsReport, "ContentPacks", isContentPack: true, manifests, analysesByPath, analysesByName);

        if (TryGetProperty(modsReport, "SkippedMods", out var skipped) && skipped.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in skipped.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                var directory = GetString(item, "Directory");
                manifests.TryGetValue(NormalizePath(directory), out var manifest);
                var name = FirstNonEmpty(GetString(item, "Name"), manifest?.Name, Path.GetFileName(directory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)));
                var version = FirstNonEmpty(GetString(item, "Version"), manifest?.Version ?? string.Empty);
                var author = manifest?.Author ?? string.Empty;
                var reason = FirstNonEmpty(GetString(item, "Reason"), manifest is null ? string.Empty : "mod was skipped by the CLI");
                entries.Add(new ModScanEntry(name, version, author, ModVerdict.Fail, reason, directory));
            }
        }

        var mods = entries
            .OrderBy(mod => mod.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(mod => mod.Name, StringComparer.Ordinal)
            .ToList();
        return new ModScanResult(manifestResult.ModsDir, mods, null, FromCliAnalysis: true);
    }

    private static void AddLoaded(
        List<ModScanEntry> entries,
        JsonElement modsReport,
        string propertyName,
        bool isContentPack,
        Dictionary<string, ModScanEntry> manifests,
        Dictionary<string, JsonElement> analysesByPath,
        Dictionary<string, JsonElement> analysesByName)
    {
        if (!TryGetProperty(modsReport, propertyName, out var array) || array.ValueKind != JsonValueKind.Array)
        {
            return;
        }

        foreach (var item in array.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            var directory = GetString(item, "Directory");
            manifests.TryGetValue(NormalizePath(directory), out var manifest);
            var name = FirstNonEmpty(GetString(item, "Name"), manifest?.Name ?? string.Empty, Path.GetFileName(directory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)));
            var version = FirstNonEmpty(GetString(item, "Version"), manifest?.Version ?? string.Empty);
            var author = FirstNonEmpty(GetString(item, "Author"), manifest?.Author ?? string.Empty);

            JsonElement? analysis = null;
            var dllPath = NormalizePath(GetString(item, "DllPath"));
            if (dllPath.Length > 0 && analysesByPath.TryGetValue(dllPath, out var byPath))
            {
                analysis = byPath;
            }
            else if (analysesByName.TryGetValue(name, out var byName))
            {
                analysis = byName;
            }

            var (verdict, reason) = Classify(isContentPack, analysis, manifest?.Reason);
            entries.Add(new ModScanEntry(name, version, author, verdict, reason, directory));
        }
    }

    private static (ModVerdict Verdict, string Reason) Classify(bool isContentPack, JsonElement? analysis, string? manifestReason = null)
    {
        if (isContentPack)
        {
            // Content packs are data-only mods loaded by their framework mod at runtime; there is no
            // assembly to AOT-compile, so they are compatible by design (framework compatibility is
            // checked on the framework code mod itself).
            var label = string.IsNullOrWhiteSpace(manifestReason) ? "content pack" : manifestReason.Trim();
            if (!label.Contains("content pack", StringComparison.OrdinalIgnoreCase))
            {
                label = "content pack" + (label.Length > 0 ? " for " + label : string.Empty);
            }

            return (ModVerdict.Pass, label + " (data-only; loaded by its framework mod)");
        }

        if (analysis is not { } report)
        {
            return (ModVerdict.Warn, "not analyzed (no assembly report)");
        }

        var level = GetString(report, "CompatibilityLevel");
        var errors = GetInt(report, "ErrorIssues");
        var warnings = GetInt(report, "WarningIssues");
        var unsupportedApis = GetInt(report, "UnsupportedApis");
        var dynamicHarmony = GetInt(report, "DynamicHarmonyCalls");
        var harmonyPatches = GetInt(report, "HarmonyPatches");
        var pInvokes = GetInt(report, "PInvokeImports");
        var reflectionEmit = GetBool(report, "UsesReflectionEmit");

        if (string.Equals(level, "Green", StringComparison.OrdinalIgnoreCase))
        {
            var harmony = harmonyPatches > 0 ? $" ({harmonyPatches} Harmony patch{(harmonyPatches == 1 ? string.Empty : "es")})" : string.Empty;
            return (ModVerdict.Pass, "compatible" + harmony);
        }

        if (string.Equals(level, "Red", StringComparison.OrdinalIgnoreCase))
        {
            var details = new List<string>();
            if (errors > 0) details.Add($"{errors} error issue(s)");
            if (unsupportedApis > 0) details.Add($"{unsupportedApis} unsupported API(s)");
            if (reflectionEmit) details.Add("uses Reflection.Emit runtime code generation");
            if (details.Count == 0) details.Add("blocked by static analysis");
            return (ModVerdict.Fail, "will not work: " + string.Join(", ", details));
        }

        if (string.Equals(level, "Amber", StringComparison.OrdinalIgnoreCase))
        {
            var details = new List<string>();
            if (warnings > 0) details.Add($"{warnings} warning(s)");
            if (dynamicHarmony > 0) details.Add($"{dynamicHarmony} dynamic Harmony call(s)");
            if (reflectionEmit) details.Add("uses Reflection.Emit");
            if (pInvokes > 0) details.Add($"{pInvokes} P/Invoke import(s)");
            if (details.Count == 0) details.Add("needs review");
            return (ModVerdict.Warn, "caution: " + string.Join(", ", details));
        }

        return errors > 0
            ? (ModVerdict.Warn, $"compatibility not confirmed ({errors} analysis error(s))")
            : (ModVerdict.Warn, "compatibility not confirmed");
    }

    private static string NormalizePath(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return string.Empty;
        }

        try
        {
            return Path.GetFullPath(path.Trim()).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException or IOException)
        {
            return path.Trim();
        }
    }

    private static string FirstNonEmpty(params string?[] values)
    {
        foreach (var value in values)
        {
            if (!string.IsNullOrWhiteSpace(value))
            {
                return value.Trim();
            }
        }

        return string.Empty;
    }

    private static void Discover(
        string directory,
        bool isRoot,
        int depth,
        List<string> results,
        ISystemProbe probe,
        HashSet<string> visited,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (depth > MaxDiscoverDepth || (!isRoot && (Path.GetFileName(directory) ?? string.Empty).StartsWith('.')))
        {
            return;
        }

        // Guard against symlink/junction cycles: skip reparse-point children (links/junctions) and
        // visit each resolved directory at most once.
        if (!visited.Add(GetVisitKey(directory)))
        {
            return;
        }

        if (probe.FileExists(Path.Combine(directory, ManifestFileName)))
        {
            results.Add(directory);
            return;
        }

        foreach (var child in probe.GetDirectories(directory).OrderBy(static dir => dir, StringComparer.OrdinalIgnoreCase))
        {
            if (IsReparsePoint(child))
            {
                continue;
            }

            Discover(child, isRoot: false, depth + 1, results, probe, visited, cancellationToken);
        }
    }

    private static bool IsReparsePoint(string path)
    {
        try
        {
            if (!Directory.Exists(path))
            {
                return false;
            }

            return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or System.Security.SecurityException)
        {
            return false;
        }
    }

    private static string GetVisitKey(string directory)
    {
        try
        {
            var full = Path.GetFullPath(directory);
            try
            {
                var target = new DirectoryInfo(full).ResolveLinkTarget(returnFinalTarget: true);
                if (target is not null)
                {
                    full = Path.GetFullPath(target.FullName);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or PlatformNotSupportedException)
            {
                // Not a link or the target could not be resolved; fall back to the lexical path.
            }

            return Path.TrimEndingDirectorySeparator(full);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException or IOException)
        {
            return Path.TrimEndingDirectorySeparator(directory);
        }
    }

    private static ModScanEntry ScanMod(string directory, ISystemProbe probe)
    {
        var folderName = Path.GetFileName(directory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        if (string.IsNullOrWhiteSpace(folderName))
        {
            folderName = directory;
        }

        var manifestPath = Path.Combine(directory, ManifestFileName);
        string? json;
        try
        {
            json = probe.ReadAllText(manifestPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new ModScanEntry(folderName, string.Empty, string.Empty, ModVerdict.Fail, "manifest.json could not be read", directory);
        }

        if (string.IsNullOrWhiteSpace(json))
        {
            return new ModScanEntry(folderName, string.Empty, string.Empty, ModVerdict.Fail, "manifest.json is empty", directory);
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json, DocumentOptions);
        }
        catch (JsonException)
        {
            return new ModScanEntry(folderName, string.Empty, string.Empty, ModVerdict.Fail, "manifest.json is not valid JSON", directory);
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return new ModScanEntry(folderName, string.Empty, string.Empty, ModVerdict.Fail, "manifest.json must be a JSON object", directory);
            }

            var name = GetString(root, "Name");
            var author = GetString(root, "Author");
            var version = GetString(root, "Version");
            var uniqueId = GetString(root, "UniqueID");
            var entryDll = GetString(root, "EntryDll");
            var hasContentPackFor = TryGetProperty(root, "ContentPackFor", out var contentPackFor)
                && contentPackFor.ValueKind == JsonValueKind.Object;
            var contentPackFramework = hasContentPackFor ? GetString(contentPackFor, "UniqueID") : string.Empty;

            var displayName = name.Length > 0 ? name : folderName;

            var missing = new List<string>();
            if (name.Length == 0) missing.Add("Name");
            if (author.Length == 0) missing.Add("Author");
            if (version.Length == 0) missing.Add("Version");
            if (uniqueId.Length == 0) missing.Add("UniqueID");
            if (missing.Count > 0)
            {
                return new ModScanEntry(displayName, version, author, ModVerdict.Fail,
                    "manifest.json missing required field(s): " + string.Join(", ", missing), directory);
            }

            if (entryDll.Length > 0 && hasContentPackFor)
            {
                return new ModScanEntry(displayName, version, author, ModVerdict.Fail,
                    "manifest.json has both EntryDll and ContentPackFor", directory);
            }

            if (entryDll.Length == 0 && !hasContentPackFor)
            {
                return new ModScanEntry(displayName, version, author, ModVerdict.Fail,
                    "manifest.json needs EntryDll (code mod) or ContentPackFor (content pack)", directory);
            }

            if (entryDll.Length > 0)
            {
                return probe.FileExists(Path.Combine(directory, entryDll))
                    ? new ModScanEntry(displayName, version, author, ModVerdict.Pass, $"SMAPI code mod ({entryDll})", directory)
                    : new ModScanEntry(displayName, version, author, ModVerdict.Fail, $"entry DLL not found: {entryDll}", directory);
            }

            var packLabel = contentPackFramework.Length > 0 ? $"content pack for {contentPackFramework}" : "content pack";
            return probe.FileExists(Path.Combine(directory, "content.json"))
                ? new ModScanEntry(displayName, version, author, ModVerdict.Pass, packLabel, directory)
                : new ModScanEntry(displayName, version, author, ModVerdict.Warn, "content pack is missing content.json", directory);
        }
    }

    private static string GetString(JsonElement obj, string name) =>
        TryGetProperty(obj, name, out var value) && value.ValueKind == JsonValueKind.String
            ? (value.GetString() ?? string.Empty).Trim()
            : string.Empty;

    private static int GetInt(JsonElement obj, string name) =>
        TryGetProperty(obj, name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number)
            ? number
            : 0;

    private static bool GetBool(JsonElement obj, string name) =>
        TryGetProperty(obj, name, out var value) && value.ValueKind == JsonValueKind.True;

    private static bool TryGetProperty(JsonElement obj, string name, out JsonElement value)
    {
        if (obj.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in obj.EnumerateObject())
            {
                if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
                {
                    value = property.Value;
                    return true;
                }
            }
        }

        value = default;
        return false;
    }
}
