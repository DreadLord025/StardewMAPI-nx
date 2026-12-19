using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace StardewMAPI.Nx.NativeStubs;

/// <summary>Source-generated JSON settings for scanner reports, generation results and policy files.</summary>
public static class NativeStubsJson
{
    static NativeStubsJson()
    {
        Options = new JsonSerializerOptions(NativeStubsJsonContext.Default.Options)
        {
            PropertyNameCaseInsensitive = true,
        };
    }

    /// <summary>Gets the shared serializer options (indented camelCase, string enums, case-insensitive reads, source-generated metadata).</summary>
    public static JsonSerializerOptions Options { get; }

    /// <summary>Serializes <paramref name="value"/> with the shared source-generated options.</summary>
    /// <typeparam name="T">Type registered in <see cref="NativeStubsJsonContext"/>.</typeparam>
    /// <param name="value">Value to serialize.</param>
    /// <returns>Indented JSON text.</returns>
    public static string Serialize<T>(T value) => JsonSerializer.Serialize(value, GetTypeInfo<T>());

    /// <summary>Deserializes JSON produced by <see cref="Serialize{T}"/>.</summary>
    /// <typeparam name="T">Type registered in <see cref="NativeStubsJsonContext"/>.</typeparam>
    /// <param name="json">JSON text.</param>
    /// <returns>The deserialized value, or <see langword="null"/> when the JSON is <c>null</c>.</returns>
    public static T? Deserialize<T>(string json) => JsonSerializer.Deserialize(json, GetTypeInfo<T>());

    /// <summary>Writes <paramref name="value"/> as indented UTF-8 JSON without a BOM, creating parent directories.</summary>
    /// <typeparam name="T">Type registered in <see cref="NativeStubsJsonContext"/>.</typeparam>
    /// <param name="path">Destination file path.</param>
    /// <param name="value">Value to serialize.</param>
    public static void WriteFile<T>(string path, T value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        string fullPath = Path.GetFullPath(path);
        string? directory = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        File.WriteAllText(fullPath, Serialize(value), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
    }

    private static JsonTypeInfo<T> GetTypeInfo<T>()
    {
        if (Options.GetTypeInfo(typeof(T)) is JsonTypeInfo<T> info)
        {
            return info;
        }

        throw new NotSupportedException($"Type '{typeof(T).FullName}' is not registered in {nameof(NativeStubsJsonContext)}.");
    }
}
