using System.Text.Json;

namespace StardewMAPI.Nx.Gui.Core;

public sealed record ManifestStage(string Name, string Status);

public sealed record ManifestArtifact(string Name, string? Path, long? Bytes, string? Sha256);

/// <summary>Tolerant reader for the CLI's <c>&lt;output&gt;/build-manifest.json</c>.</summary>
public sealed record BuildManifestSummary(
    bool Success,
    string? OutputDir,
    IReadOnlyList<ManifestStage> Stages,
    IReadOnlyList<ManifestArtifact> Artifacts,
    IReadOnlyList<string> Errors);

public static class BuildManifestReader
{
    public const string FileName = "build-manifest.json";

    public static BuildManifestSummary? TryRead(string? outputDir)
    {
        if (string.IsNullOrWhiteSpace(outputDir))
        {
            return null;
        }

        string path;
        try
        {
            path = Path.Combine(outputDir.Trim().Trim('"'), FileName);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }

        try
        {
            return File.Exists(path) ? TryParse(File.ReadAllText(path)) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public static BuildManifestSummary? TryParse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            var success = TryGetProperty(root, "Success", out var successElement) && successElement.ValueKind == JsonValueKind.True;
            var outputDir = GetString(root, "OutputDir");

            var stages = new List<ManifestStage>();
            if (TryGetProperty(root, "Stages", out var stagesElement) && stagesElement.ValueKind == JsonValueKind.Array)
            {
                foreach (var stage in stagesElement.EnumerateArray())
                {
                    var name = GetString(stage, "Name");
                    if (name is not null)
                    {
                        stages.Add(new ManifestStage(name, GetString(stage, "Status") ?? string.Empty));
                    }
                }
            }

            var artifacts = new List<ManifestArtifact>();
            if (TryGetProperty(root, "Artifacts", out var artifactsElement) && artifactsElement.ValueKind == JsonValueKind.Array)
            {
                foreach (var artifact in artifactsElement.EnumerateArray())
                {
                    var name = GetString(artifact, "Name");
                    var path = GetString(artifact, "Path");
                    long? bytes = TryGetProperty(artifact, "Bytes", out var bytesElement) && bytesElement.TryGetInt64(out var parsedBytes)
                        ? parsedBytes
                        : null;
                    var sha256 = GetString(artifact, "Sha256");
                    if (name is not null || path is not null)
                    {
                        artifacts.Add(new ManifestArtifact(name ?? string.Empty, path, bytes, sha256));
                    }
                }
            }

            var errors = new List<string>();
            if (TryGetProperty(root, "Errors", out var errorsElement) && errorsElement.ValueKind == JsonValueKind.Array)
            {
                foreach (var error in errorsElement.EnumerateArray())
                {
                    if (error.ValueKind == JsonValueKind.String && error.GetString() is { } text)
                    {
                        errors.Add(text);
                    }
                }
            }

            return new BuildManifestSummary(success, outputDir, stages, artifacts, errors);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static bool TryGetProperty(JsonElement element, string name, out JsonElement value)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in element.EnumerateObject())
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

    private static string? GetString(JsonElement element, string name) =>
        TryGetProperty(element, name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}
