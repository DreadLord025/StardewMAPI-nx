using System.Text.Json.Serialization;

namespace StardewMAPI.Nx.Xnb;

/// <summary>Source-generated JSON serialization context for XNB audit reports and documents.</summary>
[JsonSourceGenerationOptions(
    WriteIndented = true,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(XnbContentReport))]
[JsonSerializable(typeof(XnbDocument))]
[JsonSerializable(typeof(XnbEffectReport))]
[JsonSerializable(typeof(XnbCountEntry))]
[JsonSerializable(typeof(XnbScanFailure))]
public sealed partial class XnbJsonContext : JsonSerializerContext
{
}
