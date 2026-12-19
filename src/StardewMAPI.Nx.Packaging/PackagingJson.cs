using System.Text.Json;
using System.Text.Json.Serialization;

namespace StardewMAPI.Nx.Packaging;

/// <summary>
/// Serialization helpers for packaging JSON documents. All documents use camelCase,
/// indented JSON, string enums and UTF-8 without BOM, and rely on System.Text.Json
/// source generation (no reflection-based serialization at runtime).
/// </summary>
public static class PackagingJson
{
    private static readonly JsonSerializerOptions Options = PackagingJsonContext.Default.Options;

    /// <summary>Serialize a value with the packaging JSON profile.</summary>
    public static string Serialize<T>(T value)
    {
        ArgumentNullException.ThrowIfNull(value);
        // Normalize line endings so indented output is deterministic across platforms.
        return JsonSerializer.Serialize(value, Options).Replace("\r\n", "\n", StringComparison.Ordinal);
    }

    /// <summary>Deserialize a value with the packaging JSON profile.</summary>
    public static T Deserialize<T>(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        if (JsonSerializer.Deserialize(json, typeof(T), Options) is T value)
        {
            return value;
        }

        throw new JsonException($"JSON could not be deserialized as {typeof(T).Name}.");
    }

    /// <summary>Deserialize a <see cref="BuildPlan"/> document.</summary>
    public static BuildPlan DeserializePlan(string json) => Deserialize<BuildPlan>(json);

    /// <summary>
    /// Deserialize a mods manifest file. Accepts either a top-level JSON array of
    /// mod entries or an object with a <c>mods</c> array.
    /// </summary>
    public static IReadOnlyList<ModManifest> DeserializeModManifests(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        if (json.TrimStart().StartsWith("[", StringComparison.Ordinal))
        {
            return Deserialize<List<ModManifest>>(json);
        }

        return Deserialize<ModManifestDocument>(json).Mods;
    }
}

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    WriteIndented = true,
    UseStringEnumConverter = true)]
[JsonSerializable(typeof(BuildPlan))]
[JsonSerializable(typeof(BuildStage))]
[JsonSerializable(typeof(ModBakeManifest))]
[JsonSerializable(typeof(VersionMetadata))]
[JsonSerializable(typeof(ModManifest))]
[JsonSerializable(typeof(ModManifestDocument))]
[JsonSerializable(typeof(List<ModManifest>))]
[JsonSerializable(typeof(PayloadBuildOptions))]
[JsonSerializable(typeof(PayloadBuildResult))]
internal sealed partial class PackagingJsonContext : JsonSerializerContext
{
}
