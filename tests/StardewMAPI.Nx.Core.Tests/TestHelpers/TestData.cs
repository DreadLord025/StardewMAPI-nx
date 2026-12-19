using System.Text.Json;

namespace StardewMAPI.Nx.Core.Tests;

/// <summary>Shared builders for fake game installs, manifests, and resolver candidates.</summary>
internal static class TestData
{
    public const string GameDepsJson = """
        {
          "runtimeTarget": { "name": ".NETCoreApp,Version=v6.0" },
          "targets": {
            ".NETCoreApp,Version=v6.0": {
              "Stardew Valley/1.6.15": {
                "runtime": {}
              }
            }
          }
        }
        """;

    public static string CreateGameInstall(
        TempDirectory temp,
        string relativePath = "Game",
        bool includeSecondaryFiles = true,
        bool createContent = true,
        string? depsJson = null)
    {
        var prefix = relativePath.TrimEnd('/', '\\');
        temp.CreateDirectory(prefix);
        temp.CreateFile($"{prefix}/Stardew Valley.dll");
        if (createContent)
        {
            temp.CreateDirectory($"{prefix}/Content");
        }

        if (includeSecondaryFiles)
        {
            temp.CreateFile($"{prefix}/StardewValley.GameData.dll");
            temp.CreateFile($"{prefix}/MonoGame.Framework.dll");
            temp.CreateFile($"{prefix}/xTile.dll");
            temp.CreateFile($"{prefix}/BmFont.dll");
        }

        if (depsJson is not null)
        {
            temp.CreateFile($"{prefix}/Stardew Valley.deps.json", depsJson);
        }

        return temp.PathOf(prefix);
    }

    private static string JsonString(string value) => JsonSerializer.Serialize(value);

    public static string SourceManifest(
        string uniqueId,
        string version = "1.0.0",
        string entryDll = "Mod.dll",
        string dependenciesJson = "[]",
        string? extraJson = null)
    {
        var extra = extraJson is null ? string.Empty : ",\n  " + extraJson;
        return $$"""
            {
              "Name": {{JsonString(uniqueId)}},
              "Author": "Tests",
              "Version": {{JsonString(version)}},
              "Description": {{JsonString("Test mod " + uniqueId)}},
              "UniqueID": {{JsonString(uniqueId)}},
              "EntryDll": {{JsonString(entryDll)}},
              "Dependencies": {{dependenciesJson}}{{extra}}
            }
            """;
    }

    public static string ContentPackManifest(
        string uniqueId,
        string version = "1.0.0",
        string contentPackFor = "Pathoschild.ContentPatcher",
        string? minimumVersion = null,
        string dependenciesJson = "[]")
    {
        var minimum = minimumVersion is null ? string.Empty : $",\n    \"MinimumVersion\": {JsonString(minimumVersion)}";
        return $$"""
            {
              "Name": {{JsonString(uniqueId)}},
              "Author": "Tests",
              "Version": {{JsonString(version)}},
              "UniqueID": {{JsonString(uniqueId)}},
              "ContentPackFor": {
                "UniqueID": {{JsonString(contentPackFor)}}{{minimum}}
              },
              "Dependencies": {{dependenciesJson}}
            }
            """;
    }

    public static ModCandidate Candidate(
        string uniqueId,
        string version = "1.0.0",
        IEnumerable<(string UniqueID, string? MinimumVersion, bool IsRequired)>? dependencies = null,
        string? directory = null,
        string? entryDll = "Mod.dll",
        string? contentPackFor = null,
        IReadOnlyList<string>? errors = null)
    {
        var parsedDependencies = dependencies?
            .Select(dependency => new ModDependency
            {
                UniqueID = dependency.UniqueID,
                MinimumVersion = dependency.MinimumVersion,
                ParsedMinimumVersion = dependency.MinimumVersion is null
                    ? null
                    : SemanticVersion.Parse(dependency.MinimumVersion),
                IsRequired = dependency.IsRequired,
            })
            .ToArray() ?? [];

        var manifest = new ModManifest
        {
            Name = uniqueId,
            Author = "Tests",
            Version = version,
            ParsedVersion = SemanticVersion.Parse(version),
            UniqueID = uniqueId,
            EntryDll = contentPackFor is null ? entryDll : null,
            ContentPackFor = contentPackFor is null
                ? null
                : new ContentPackFor { UniqueID = contentPackFor },
            Dependencies = parsedDependencies,
        };

        var modDirectory = directory ?? Path.Combine(Path.GetTempPath(), "StardewMAPI.Nx.Tests", "virtual", uniqueId);
        var candidateErrors = errors ?? [];
        var isInvalid = candidateErrors.Count > 0;

        return new ModCandidate
        {
            Directory = modDirectory,
            ManifestPath = Path.Combine(modDirectory, "manifest.json"),
            DllPath = manifest.EntryDll is null || isInvalid ? null : Path.Combine(modDirectory, manifest.EntryDll),
            Manifest = isInvalid ? null : manifest,
            Kind = isInvalid ? ModKind.Unknown : manifest.Kind,
            Errors = candidateErrors,
        };
    }

    public static JsonElement ParseJsonElement(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }
}
