using System.Text.Json;
using System.Text.Json.Serialization;

namespace StardewMAPI.Nx.SwitchAssets;

/// <summary>Shared deterministic JSON settings for reports and manifests.</summary>
public static class SwitchAssetsJson
{
    /// <summary>Gets the serializer options used by the library CLI and consumers.</summary>
    public static JsonSerializerOptions Options { get; } = CreateOptions();

    /// <summary>Serializes a value to indented camelCase JSON with string enums.</summary>
    public static string Serialize<T>(T value) => JsonSerializer.Serialize(value, Options);

    private static JsonSerializerOptions CreateOptions()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            WriteIndented = true,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        };
        options.Converters.Add(new JsonStringEnumConverter());
        return options;
    }
}
