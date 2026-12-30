using System.Reflection;
using System.Text.Json;

namespace StardewMAPI.Nx.Patcher;

/// <summary>
/// Maps mod assembly simple names to the owning mod's manifest <c>UniqueID</c>
/// (the Harmony instance ID mods pass to <c>new Harmony(...)</c>).
/// </summary>
/// <remarks>
/// A mod folder is a directory containing <c>manifest.json</c>; nested folders with their own
/// manifest are separate mods. The manifest <c>EntryDll</c> (resolved to its assembly simple name
/// when readable, else its file stem) claims its assembly first; other DLLs under the same mod
/// folder are claimed only when no entry DLL claims the name (well-known framework assemblies such as
/// <c>0Harmony</c>, <c>StardewModdingAPI</c> and <c>Newtonsoft.Json</c> are never claimed as dependencies).
/// An assembly name claimed by more than one mod is left unmapped so the plan falls back to the assembly
/// simple name instead of guessing an owner.
/// </remarks>
public sealed class ModOwnerResolver
{
    /// <summary>
    /// Framework/library assemblies that the pipeline supplies itself (or that mods sometimes bundle next to
    /// their entry DLL). They are never claimed as a mod's dependency assembly, so a mod that bundles
    /// <c>0Harmony.dll</c> or <c>StardewModdingAPI.dll</c> does not inherit those assemblies' Harmony calls.
    /// </summary>
    private static readonly HashSet<string> FrameworkAssemblyNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "0Harmony", "StardewModdingAPI", "SMAPI.Toolkit", "SMAPI.Toolkit.CoreInterfaces",
        "Newtonsoft.Json", "Newtonsoft.Json.Bson", "Mono.Cecil", "Mono.Cecil.Pdb", "Mono.Cecil.Mdb", "Mono.Cecil.Rocks",
        "MonoMod.RuntimeDetour", "MonoMod.Utils", "MonoMod.ILHelpers", "MonoMod.Backports", "MonoMod.Common",
        "SkiaSharp", "BakedMods", "netstandard", "mscorlib", "TMXTile", "Pathoschild.Http.Client",
        "Markdig", "System.Net.Http.Formatting", "HtmlAgilityPack", "Pintail", "VdfConverter",
    };

    private readonly Dictionary<string, string> _ownersByAssembly;

    private ModOwnerResolver(Dictionary<string, string> ownersByAssembly)
    {
        _ownersByAssembly = ownersByAssembly;
    }

    /// <summary>A resolver with no mappings (every assembly resolves to its own simple name).</summary>
    public static ModOwnerResolver Empty { get; } = new(new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase));

    /// <summary>Assembly simple name → mod manifest UniqueID mappings, ordered by ordinal key.</summary>
    public IReadOnlyDictionary<string, string> OwnersByAssembly => _ownersByAssembly;

    /// <summary>Scans <paramref name="modsDirectory"/> recursively for mod <c>manifest.json</c> files and builds the assembly → UniqueID map.</summary>
    /// <param name="modsDirectory">Prepared mods root (or a single mod folder).</param>
    /// <exception cref="DirectoryNotFoundException">The directory does not exist.</exception>
    public static ModOwnerResolver FromModsDirectory(string modsDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(modsDirectory);
        var root = Path.GetFullPath(modsDirectory);
        if (!Directory.Exists(root))
        {
            throw new DirectoryNotFoundException($"Mods directory not found: {root}");
        }

        var manifestPaths = EnumerateManifests(root)
            .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
            .ThenBy(path => path, StringComparer.Ordinal)
            .ToList();
        return FromManifestFiles(manifestPaths);
    }

    /// <summary>Best-effort recursive manifest scan: skips unreadable folders and reparse points, matches manifest.json case-insensitively.</summary>
    private static IEnumerable<string> EnumerateManifests(string root)
    {
        var results = new List<string>();
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        Walk(root);
        results.Sort(StringComparer.OrdinalIgnoreCase);
        return results;

        void Walk(string directory)
        {
            string normalized;
            try
            {
                normalized = NormalizeDirectory(directory);
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException or IOException)
            {
                return;
            }

            if (!visited.Add(normalized))
            {
                return;
            }

            try
            {
                if (!Directory.Exists(normalized))
                {
                    return;
                }

                FileAttributes attributes = File.GetAttributes(normalized);
                if ((attributes & FileAttributes.ReparsePoint) != 0)
                {
                    return;
                }

                foreach (string file in Directory.EnumerateFiles(normalized, "*", SearchOption.TopDirectoryOnly))
                {
                    if (string.Equals(Path.GetFileName(file), "manifest.json", StringComparison.OrdinalIgnoreCase))
                    {
                        results.Add(file);
                    }
                }

                foreach (string subdirectory in Directory.EnumerateDirectories(normalized, "*", SearchOption.TopDirectoryOnly))
                {
                    Walk(subdirectory);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                // Best-effort: an unreadable folder is skipped; affected assemblies fall back to their simple names.
            }
        }
    }

    /// <summary>Builds the map from explicit <c>manifest.json</c> paths.</summary>
    /// <param name="manifestPaths">Mod manifest paths; missing or unparsable manifests are ignored.</param>
    public static ModOwnerResolver FromManifestFiles(IEnumerable<string> manifestPaths)
    {
        ArgumentNullException.ThrowIfNull(manifestPaths);

        var manifests = new List<(string ModDirectory, string UniqueId, string EntryDll)>();
        foreach (var raw in manifestPaths)
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                continue;
            }

            string manifestPath;
            try
            {
                manifestPath = Path.GetFullPath(raw);
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
                continue;
            }

            if (!File.Exists(manifestPath) || !TryReadManifest(manifestPath, out var uniqueId, out var entryDll))
            {
                continue;
            }

            var directory = Path.GetDirectoryName(manifestPath);
            if (!string.IsNullOrEmpty(directory))
            {
                manifests.Add((directory, uniqueId, entryDll));
            }
        }

        var modDirectories = new HashSet<string>(manifests.Select(manifest => NormalizeDirectory(manifest.ModDirectory)), StringComparer.OrdinalIgnoreCase);
        var entryClaims = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        var dependencyClaims = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);

        foreach (var manifest in manifests
                     .OrderBy(item => item.ModDirectory, StringComparer.OrdinalIgnoreCase)
                     .ThenBy(item => item.ModDirectory, StringComparer.Ordinal))
        {
            var entryPath = ResolveEntryPath(manifest.ModDirectory, manifest.EntryDll);
            if (entryPath is null || !File.Exists(entryPath))
            {
                entryPath = null;
            }
            else
            {
                var entryAssemblyName = ReadAssemblyName(entryPath) ?? Path.GetFileNameWithoutExtension(entryPath);
                if (!string.IsNullOrWhiteSpace(entryAssemblyName))
                {
                    AddClaim(entryClaims, entryAssemblyName, manifest.UniqueId);
                }
            }

            foreach (var dllPath in EnumerateModDlls(manifest.ModDirectory, modDirectories))
            {
                if (entryPath is not null && string.Equals(dllPath, entryPath, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                string fileStem = Path.GetFileNameWithoutExtension(dllPath);
                if (FrameworkAssemblyNames.Contains(fileStem))
                {
                    continue;
                }

                var assemblyName = ReadAssemblyName(dllPath) ?? fileStem;
                if (!string.IsNullOrWhiteSpace(assemblyName) && !FrameworkAssemblyNames.Contains(assemblyName))
                {
                    AddClaim(dependencyClaims, assemblyName, manifest.UniqueId);
                }
            }
        }

        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var candidates = new SortedSet<string>(entryClaims.Keys, StringComparer.OrdinalIgnoreCase);
        candidates.UnionWith(dependencyClaims.Keys);
        foreach (var assemblyName in candidates)
        {
            if (!entryClaims.TryGetValue(assemblyName, out var owners) || owners.Count == 0)
            {
                dependencyClaims.TryGetValue(assemblyName, out owners);
            }

            if (owners is { Count: 1 })
            {
                map[assemblyName] = owners.First();
            }
        }

        return new ModOwnerResolver(map);
    }

    /// <summary>Resolve the Harmony owner ID for a source assembly simple name.</summary>
    /// <param name="sourceAssembly">Assembly simple name recorded by the scanner.</param>
    /// <returns>The owning mod's manifest UniqueID when mapped; otherwise <paramref name="sourceAssembly"/>.</returns>
    public string Resolve(string sourceAssembly)
    {
        if (!string.IsNullOrWhiteSpace(sourceAssembly) &&
            _ownersByAssembly.TryGetValue(sourceAssembly, out var owner) &&
            !string.IsNullOrWhiteSpace(owner))
        {
            return owner;
        }

        return sourceAssembly;
    }

    /// <summary>Try to resolve the Harmony owner ID for a source assembly simple name.</summary>
    public bool TryGetOwner(string sourceAssembly, out string owner)
    {
        if (!string.IsNullOrWhiteSpace(sourceAssembly) &&
            _ownersByAssembly.TryGetValue(sourceAssembly, out var mapped) &&
            !string.IsNullOrWhiteSpace(mapped))
        {
            owner = mapped;
            return true;
        }

        owner = sourceAssembly;
        return false;
    }

    /// <summary>Adapt the resolver to the <c>modIdResolver</c> delegate accepted by <see cref="HarmonyPlanBuilder"/>.</summary>
    public Func<string, string> AsModIdResolver() => Resolve;

    private static void AddClaim(Dictionary<string, HashSet<string>> claims, string assemblyName, string uniqueId)
    {
        if (!claims.TryGetValue(assemblyName, out var owners))
        {
            owners = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            claims[assemblyName] = owners;
        }

        owners.Add(uniqueId);
    }

    private static bool TryReadManifest(string manifestPath, out string uniqueId, out string entryDll)
    {
        uniqueId = "";
        entryDll = "";
        try
        {
            using var document = JsonDocument.Parse(
                File.ReadAllText(manifestPath),
                new JsonDocumentOptions
                {
                    CommentHandling = JsonCommentHandling.Skip,
                    AllowTrailingCommas = true,
                });
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                return false;
            }

            foreach (var property in document.RootElement.EnumerateObject())
            {
                if (property.Value.ValueKind != JsonValueKind.String)
                {
                    continue;
                }

                if (property.Name.Equals("UniqueID", StringComparison.OrdinalIgnoreCase))
                {
                    uniqueId = property.Value.GetString()?.Trim() ?? "";
                }
                else if (property.Name.Equals("EntryDll", StringComparison.OrdinalIgnoreCase))
                {
                    entryDll = property.Value.GetString()?.Trim() ?? "";
                }
            }
        }
        catch (Exception)
        {
            // Unreadable or malformed manifests are ignored; the caller falls back to assembly names.
            return false;
        }

        return uniqueId.Length > 0;
    }

    private static string? ResolveEntryPath(string modDirectory, string entryDll)
    {
        if (string.IsNullOrWhiteSpace(entryDll))
        {
            return null;
        }

        var root = NormalizeDirectory(modDirectory);
        var relative = entryDll.Trim().Replace('\\', '/').TrimStart('/');
        if (relative.Length == 0 || Path.IsPathRooted(relative))
        {
            return null;
        }

        string candidate;
        try
        {
            candidate = Path.GetFullPath(Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar)));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }

        if (!IsUnder(candidate, root))
        {
            return null;
        }

        if (File.Exists(candidate))
        {
            return candidate;
        }

        // Case-insensitive fallback for case-sensitive filesystems (manifest EntryDll casing may differ).
        return ResolveCaseInsensitive(root, relative.Split('/', StringSplitOptions.RemoveEmptyEntries)) ?? candidate;
    }

    private static string? ResolveCaseInsensitive(string root, IReadOnlyList<string> segments)
    {
        string current = root;
        foreach (string segment in segments)
        {
            try
            {
                if (!Directory.Exists(current))
                {
                    return null;
                }

                string? match = Directory.EnumerateFileSystemEntries(current, "*", SearchOption.TopDirectoryOnly)
                    .FirstOrDefault(entry => string.Equals(Path.GetFileName(entry), segment, StringComparison.OrdinalIgnoreCase));
                if (match is null)
                {
                    return null;
                }

                current = match;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                return null;
            }
        }

        return current;
    }

    private static IEnumerable<string> EnumerateModDlls(string modDirectory, HashSet<string> modDirectories)
    {
        var results = new List<string>();
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        Walk(NormalizeDirectory(modDirectory));
        results.Sort(StringComparer.OrdinalIgnoreCase);
        return results;

        void Walk(string directory)
        {
            try
            {
                if (!visited.Add(directory) || !Directory.Exists(directory))
                {
                    return;
                }

                if ((File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0)
                {
                    return;
                }

                foreach (var file in Directory.EnumerateFiles(directory, "*.dll", SearchOption.TopDirectoryOnly))
                {
                    results.Add(Path.GetFullPath(file));
                }

                foreach (var subdirectory in Directory.EnumerateDirectories(directory, "*", SearchOption.TopDirectoryOnly))
                {
                    var full = NormalizeDirectory(subdirectory);
                    if (modDirectories.Contains(full))
                    {
                        continue; // nested mod root: its DLLs belong to that mod
                    }

                    Walk(full);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                // Best-effort: an unreadable folder is skipped; affected assemblies fall back to their simple names.
            }
        }
    }

    private static string? ReadAssemblyName(string dllPath)
    {
        try
        {
            var name = AssemblyName.GetAssemblyName(dllPath).Name;
            return string.IsNullOrWhiteSpace(name) ? null : name;
        }
        catch (Exception)
        {
            // Native or unreadable DLL: fall back to the file stem.
            return null;
        }
    }

    private static string NormalizeDirectory(string directory) =>
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));

    private static bool IsUnder(string candidate, string root)
    {
        var normalizedRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        var normalizedCandidate = Path.TrimEndingDirectorySeparator(Path.GetFullPath(candidate));
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (string.Equals(normalizedCandidate, normalizedRoot, comparison))
        {
            return true;
        }

        return normalizedCandidate.StartsWith(normalizedRoot + Path.DirectorySeparatorChar, comparison);
    }
}
