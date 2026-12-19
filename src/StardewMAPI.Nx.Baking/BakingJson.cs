using System.Text.Json;
using System.Text.Json.Serialization;

namespace StardewMAPI.Nx.Baking;

/// <summary>
/// Source-generated JSON serialization for baking manifests and results.
/// No reflection-based serializer is used.
/// </summary>
public static class BakingJson
{
    /// <summary>Serialize a baked catalog manifest to indented camelCase JSON with <c>\n</c> line endings.</summary>
    /// <param name="manifest">The manifest to serialize.</param>
    /// <returns>The JSON text.</returns>
    public static string SerializeManifest(BakedCatalogManifest manifest)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        return Normalize(JsonSerializer.Serialize(manifest, BakingJsonContext.Default.BakedCatalogManifest));
    }

    /// <summary>Deserialize a baked catalog manifest from JSON.</summary>
    /// <param name="json">The JSON text.</param>
    /// <returns>The manifest, or <c>null</c> if the JSON is <c>null</c>.</returns>
    public static BakedCatalogManifest? DeserializeManifest(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        return JsonSerializer.Deserialize(json, BakingJsonContext.Default.BakedCatalogManifest);
    }

    /// <summary>Serialize a baking result to indented camelCase JSON with <c>\n</c> line endings.</summary>
    /// <param name="result">The result to serialize.</param>
    /// <returns>The JSON text.</returns>
    public static string SerializeResult(BakingResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        return Normalize(JsonSerializer.Serialize(result, BakingJsonContext.Default.BakingResult));
    }

    private static string Normalize(string json) => json.Replace("\r\n", "\n", StringComparison.Ordinal);
}

/// <summary>Source-generated serializer context for baking models.</summary>
[JsonSourceGenerationOptions(
    WriteIndented = true,
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(BakedCatalogManifest))]
[JsonSerializable(typeof(BakingResult))]
internal sealed partial class BakingJsonContext : JsonSerializerContext;
