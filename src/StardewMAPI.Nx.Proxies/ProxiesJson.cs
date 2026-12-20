using System.Text.Json;
using System.Text.Json.Serialization;

namespace StardewMAPI.Nx.Proxies;

/// <summary>
/// Source-generated JSON serialization for GetApi proxy scan reports, plans and generation results.
/// No reflection-based serializer is used.
/// </summary>
public static class ProxiesJson
{
    /// <summary>Serialize a scan report to indented camelCase JSON with <c>\n</c> line endings.</summary>
    /// <param name="report">The report to serialize.</param>
    /// <returns>The JSON text.</returns>
    public static string SerializeScanReport(ApiScanReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        return Normalize(JsonSerializer.Serialize(report, ProxiesJsonContext.Default.ApiScanReport));
    }

    /// <summary>Deserialize a scan report from JSON.</summary>
    /// <param name="json">The JSON text.</param>
    /// <returns>The report, or <c>null</c> if the JSON is <c>null</c>.</returns>
    public static ApiScanReport? DeserializeScanReport(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        return JsonSerializer.Deserialize(json, ProxiesJsonContext.Default.ApiScanReport);
    }

    /// <summary>Serialize a proxy plan to indented camelCase JSON with <c>\n</c> line endings.</summary>
    /// <param name="plan">The plan to serialize.</param>
    /// <returns>The JSON text.</returns>
    public static string SerializePlan(ApiProxyPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        return Normalize(JsonSerializer.Serialize(plan, ProxiesJsonContext.Default.ApiProxyPlan));
    }

    /// <summary>Deserialize a proxy plan from JSON.</summary>
    /// <param name="json">The JSON text.</param>
    /// <returns>The plan, or <c>null</c> if the JSON is <c>null</c>.</returns>
    public static ApiProxyPlan? DeserializePlan(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        return JsonSerializer.Deserialize(json, ProxiesJsonContext.Default.ApiProxyPlan);
    }

    /// <summary>Serialize a generation result (<c>api-proxies.json</c>) to indented camelCase JSON with <c>\n</c> line endings.</summary>
    /// <param name="result">The result to serialize. The generated <see cref="ApiProxyGenerationResult.Source"/> is not included.</param>
    /// <returns>The JSON text.</returns>
    public static string SerializeGenerationResult(ApiProxyGenerationResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        return Normalize(JsonSerializer.Serialize(result, ProxiesJsonContext.Default.ApiProxyGenerationResult));
    }

    /// <summary>Deserialize a generation result from JSON.</summary>
    /// <param name="json">The JSON text.</param>
    /// <returns>The result, or <c>null</c> if the JSON is <c>null</c>.</returns>
    public static ApiProxyGenerationResult? DeserializeGenerationResult(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        return JsonSerializer.Deserialize(json, ProxiesJsonContext.Default.ApiProxyGenerationResult);
    }

    private static string Normalize(string json) => json.Replace("\r\n", "\n", StringComparison.Ordinal);
}

/// <summary>Source-generated serializer context for GetApi proxy models.</summary>
[JsonSourceGenerationOptions(
    WriteIndented = true,
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(ApiScanReport))]
[JsonSerializable(typeof(ApiProxyPlan))]
[JsonSerializable(typeof(ApiProxyGenerationResult))]
internal sealed partial class ProxiesJsonContext : JsonSerializerContext;
