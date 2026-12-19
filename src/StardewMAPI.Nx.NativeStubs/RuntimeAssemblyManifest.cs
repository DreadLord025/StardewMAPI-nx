using System.Text.Json;

namespace StardewMAPI.Nx.NativeStubs;

/// <summary>Reads .NET runtime-pack assembly file names from <c>*.deps.json</c> manifests.</summary>
internal static class RuntimeAssemblyManifest
{
    /// <summary>
    /// Collects <c>runtime</c> asset file names of libraries whose name contains <c>Microsoft.NETCore.App</c>
    /// (for example <c>runtimepack.Microsoft.NETCore.App.Runtime.win-x64/6.0.32</c>).
    /// </summary>
    public static RuntimeManifestResult Read(IReadOnlyList<string> depsJsonPaths)
    {
        var fileNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var problems = new List<(string FileName, string Message)>();
        bool foundLibrary = false;

        foreach (string path in depsJsonPaths)
        {
            string fileName = Path.GetFileName(path);
            try
            {
                using JsonDocument document = JsonDocument.Parse(
                    File.ReadAllBytes(path),
                    new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });

                if (document.RootElement.ValueKind != JsonValueKind.Object
                    || !document.RootElement.TryGetProperty("targets", out JsonElement targets)
                    || targets.ValueKind != JsonValueKind.Object)
                {
                    problems.Add((fileName, "no 'targets' object found"));
                    continue;
                }

                foreach (JsonProperty target in targets.EnumerateObject())
                {
                    if (target.Value.ValueKind != JsonValueKind.Object)
                    {
                        continue;
                    }

                    foreach (JsonProperty library in target.Value.EnumerateObject())
                    {
                        if (!IsNetCoreAppLibrary(library.Name))
                        {
                            continue;
                        }

                        foundLibrary = true;
                        if (library.Value.ValueKind == JsonValueKind.Object
                            && library.Value.TryGetProperty("runtime", out JsonElement runtime)
                            && runtime.ValueKind == JsonValueKind.Object)
                        {
                            foreach (JsonProperty asset in runtime.EnumerateObject())
                            {
                                string assetFileName = Path.GetFileName(asset.Name);
                                if (assetFileName.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
                                {
                                    fileNames.Add(assetFileName);
                                }
                            }
                        }
                    }
                }
            }
            catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
            {
                problems.Add((fileName, ex.Message));
            }
        }

        if (!foundLibrary && problems.Count == 0 && depsJsonPaths.Count > 0)
        {
            problems.Add((Path.GetFileName(depsJsonPaths[0]), "no Microsoft.NETCore.App runtime-pack library found"));
        }

        return new RuntimeManifestResult(fileNames, problems);
    }

    private static bool IsNetCoreAppLibrary(string libraryKey)
    {
        int slash = libraryKey.IndexOf('/');
        string name = slash >= 0 ? libraryKey[..slash] : libraryKey;
        return name.Contains("Microsoft.NETCore.App", StringComparison.OrdinalIgnoreCase);
    }
}

/// <summary>Result of reading runtime manifests.</summary>
/// <param name="RuntimeAssemblyFileNames">Runtime-pack managed assembly file names to skip.</param>
/// <param name="Problems">Manifest read/parse problems (file name and message).</param>
internal sealed record RuntimeManifestResult(
    IReadOnlySet<string> RuntimeAssemblyFileNames,
    IReadOnlyList<(string FileName, string Message)> Problems);
