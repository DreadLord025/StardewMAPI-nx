using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace StardewMAPI.Nx.ContentReaders;

/// <summary>
/// Source-generated JSON serialization for content-reader generation reports.
/// No reflection-based serializer is used.
/// </summary>
public static class ContentReadersJson
{
    /// <summary>Serializes <paramref name="report"/> to indented camelCase JSON with <c>\n</c> line endings.</summary>
    /// <param name="report">The report to serialize.</param>
    /// <returns>The JSON text.</returns>
    public static string Serialize(ContentReadersReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        return Normalize(JsonSerializer.Serialize(report, ContentReadersJsonContext.Default.ContentReadersReport));
    }

    /// <summary>Deserializes a report produced by <see cref="Serialize"/>.</summary>
    /// <param name="json">The JSON text.</param>
    /// <returns>The report, or <see langword="null"/> when the JSON is <c>null</c>.</returns>
    public static ContentReadersReport? Deserialize(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        return JsonSerializer.Deserialize(json, ContentReadersJsonContext.Default.ContentReadersReport);
    }

    /// <summary>Writes <paramref name="report"/> as indented UTF-8 JSON without a BOM, creating parent directories.</summary>
    /// <param name="path">The destination file path.</param>
    /// <param name="report">The report to write.</param>
    public static void WriteFile(string path, ContentReadersReport report)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(report);
        string fullPath = Path.GetFullPath(path);
        string? directory = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        File.WriteAllText(fullPath, Serialize(report), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
    }

    private static string Normalize(string json) => json.Replace("\r\n", "\n", StringComparison.Ordinal);
}

/// <summary>Source-generated serializer context for content-reader models.</summary>
[JsonSourceGenerationOptions(
    WriteIndented = true,
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(ContentReadersReport))]
internal sealed partial class ContentReadersJsonContext : JsonSerializerContext;
