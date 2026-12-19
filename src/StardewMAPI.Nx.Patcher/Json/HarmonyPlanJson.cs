using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace StardewMAPI.Nx.Patcher;

/// <summary>
/// JSON settings for the offline Harmony patch plan. Field names are camelCase and
/// enum values are camelCase strings (<c>"prefix"</c>, <c>"applied"</c>, ...), matching
/// the <c>patch-plan.json</c> contract accepted by SMAPI no-JIT <c>HarmonyPlanRegistry</c>.
/// </summary>
public static class HarmonyPlanJson
{
    /// <summary>Serializer options for patch plan models.</summary>
    public static JsonSerializerOptions Options { get; } = CreateOptions();

    private static JsonSerializerOptions CreateOptions()
    {
        var options = new JsonSerializerOptions
        {
            WriteIndented = true,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        };
        options.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase));
        return options;
    }

    /// <summary>Serializes only the plan entries as the JSON array expected by <c>HarmonyPlanRegistry.LoadFromJson</c>.</summary>
    public static string SerializeRegistry(HarmonyPatchPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        return SerializeRegistry(plan.Entries);
    }

    /// <summary>Serializes a list of plan entries as the JSON array expected by <c>HarmonyPlanRegistry.LoadFromJson</c>.</summary>
    public static string SerializeRegistry(IReadOnlyList<HarmonyPatchPlanEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        return JsonSerializer.Serialize(entries, Options);
    }

    /// <summary>Serializes the full plan (entries and dynamic calls) as a JSON object.</summary>
    public static string SerializePlan(HarmonyPatchPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        return JsonSerializer.Serialize(plan, Options);
    }

    /// <summary>Deserializes a registry-shaped JSON array of plan entries.</summary>
    public static List<HarmonyPatchPlanEntry>? DeserializeRegistry(string json) =>
        JsonSerializer.Deserialize<List<HarmonyPatchPlanEntry>>(json, Options);

    /// <summary>Deserializes a full plan JSON object.</summary>
    public static HarmonyPatchPlan? DeserializePlan(string json) =>
        JsonSerializer.Deserialize<HarmonyPatchPlan>(json, Options);

    /// <summary>Writes the registry-shaped JSON array to <paramref name="path"/> as indented UTF-8 (no BOM).</summary>
    public static void WriteRegistryFile(string path, HarmonyPatchPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        WriteFile(path, SerializeRegistry(plan));
    }

    /// <summary>Writes the full plan JSON object to <paramref name="path"/> as indented UTF-8 (no BOM).</summary>
    public static void WritePlanFile(string path, HarmonyPatchPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        WriteFile(path, SerializePlan(plan));
    }

    private static void WriteFile(string path, string json)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var fullPath = Path.GetFullPath(path);
        var directory = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        File.WriteAllText(fullPath, json, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
    }
}
