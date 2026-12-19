using System.Text.Json.Serialization;

namespace StardewMAPI.Nx.NativeStubs;

/// <summary>Source-generated JSON metadata for all serialized native-stub models (no reflection-based serialization).</summary>
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    WriteIndented = true,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    UseStringEnumConverter = true)]
[JsonSerializable(typeof(PInvokeScanReport))]
[JsonSerializable(typeof(StubGenerationResult))]
[JsonSerializable(typeof(PInvokePolicyFile))]
[JsonSerializable(typeof(PInvokePolicy))]
internal sealed partial class NativeStubsJsonContext : JsonSerializerContext;
