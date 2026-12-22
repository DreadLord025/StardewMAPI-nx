using System.Text.Json;
using System.Text.Json.Serialization;

namespace StardewMAPI.Nx.TranspilerHost;

/// <summary>
/// Wire format shared with the Patcher (<c>TranspilerHostClient</c> / <c>TranspilerIlImporter</c>).
/// The Patcher has its own copy of these DTOs; both sides must keep the property names in sync
/// (camelCase JSON, null properties omitted).
/// </summary>
public static class TranspilerProtocol
{
    public const string JobSchema = "stardewmapi-nx.transpiler-job/1";
    public const string ResultSchema = "stardewmapi-nx.transpiler-result/1";
    public const int DefaultMaxInstructions = 50000;

    public static readonly JsonSerializerOptions JsonOptions = CreateOptions();

    private static JsonSerializerOptions CreateOptions()
    {
        var options = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            PropertyNameCaseInsensitive = true,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            WriteIndented = true,
        };
        return options;
    }
}

/// <summary>One job: the original IL of one target method, run through an ordered chain of transpilers.</summary>
public sealed class TranspilerJob
{
    public string Schema { get; set; } = TranspilerProtocol.JobSchema;

    /// <summary>Absolute path of the on-disk target assembly (never the Patcher's in-memory copy).</summary>
    public string TargetAssembly { get; set; } = "";

    /// <summary>Reflection full name of the target type (<c>+</c> for nested types).</summary>
    public string TargetType { get; set; } = "";

    public string TargetMethod { get; set; } = "";

    /// <summary>Cecil-style friendly parameter type names, for example <c>System.Collections.Generic.List`1&lt;System.Int32&gt;</c>.</summary>
    public List<string> TargetParameters { get; set; } = [];

    /// <summary>Metadata token of the target method (tie-breaker only).</summary>
    public int TargetMetadataToken { get; set; }

    /// <summary>Directories probed when the target/mod assemblies reference other assemblies.</summary>
    public List<string> ProbeDirectories { get; set; } = [];

    public List<TranspilerJobItem> Transpilers { get; set; } = [];

    public int MaxInstructions { get; set; } = TranspilerProtocol.DefaultMaxInstructions;
}

public sealed class TranspilerJobItem
{
    public string Id { get; set; } = "";

    /// <summary>Absolute path of the mod assembly that declares the transpiler.</summary>
    public string Assembly { get; set; } = "";

    /// <summary>Reflection full name of the transpiler type (<c>+</c> for nested types).</summary>
    public string Type { get; set; } = "";

    public string Method { get; set; } = "";

    /// <summary>Cecil-style friendly parameter type names for overload resolution.</summary>
    public List<string> ParameterTypes { get; set; } = [];
}

public sealed class TranspilerResult
{
    public string Schema { get; set; } = TranspilerProtocol.ResultSchema;

    public bool Success { get; set; }

    public string? HarmonyVersion { get; set; }

    public string? Runtime { get; set; }

    public TranspilerError? Error { get; set; }

    public List<TranspilerStep> Steps { get; set; } = [];

    /// <summary>Every local referenced by an operand (original locals first, then locals declared by transpilers).</summary>
    public List<TranspilerLocal> Locals { get; set; } = [];

    public List<TranspilerInstruction> Instructions { get; set; } = [];

    public static TranspilerResult Failure(string stage, string message, string? detail = null, string? transpiler = null) => new()
    {
        Success = false,
        Error = new TranspilerError { Stage = stage, Message = message, Detail = detail, Transpiler = transpiler },
    };
}

public sealed class TranspilerError
{
    public string Stage { get; set; } = "";

    public string Message { get; set; } = "";

    public string? Detail { get; set; }

    public string? Transpiler { get; set; }
}

public sealed class TranspilerStep
{
    public string Transpiler { get; set; } = "";

    public int Before { get; set; }

    public int After { get; set; }

    public bool ReturnedNull { get; set; }
}

public sealed class TranspilerLocal
{
    public int Index { get; set; }

    public string Type { get; set; } = "";

    public string? Assembly { get; set; }
}

public sealed class TranspilerInstruction
{
    /// <summary>Raw IL opcode value (<c>OpCode.Value</c> as an unsigned 16-bit value).</summary>
    public int Opcode { get; set; }

    public string? OpcodeName { get; set; }

    public TranspilerOperand? Operand { get; set; }

    /// <summary>Label ids attached to this instruction (<c>CodeInstruction.labels</c>).</summary>
    public List<int>? Labels { get; set; }

    /// <summary>Exception block markers attached to this instruction (<c>CodeInstruction.blocks</c>).</summary>
    public List<TranspilerBlock>? Blocks { get; set; }
}

public sealed class TranspilerOperand
{
    /// <summary>
    /// One of: <c>null</c>, <c>int32</c>, <c>int64</c>, <c>single</c>, <c>double</c>, <c>string</c>,
    /// <c>label</c>, <c>labels</c> (switch), <c>local</c>, <c>arg</c>, <c>type</c>, <c>method</c>, <c>field</c>.
    /// </summary>
    public string Kind { get; set; } = "null";

    /// <summary>Integer value, local index or argument index depending on <see cref="Kind"/>.</summary>
    public long? Int { get; set; }

    /// <summary>Floating point value for <c>single</c>/<c>double</c>.</summary>
    public double? Float { get; set; }

    public string? String { get; set; }

    /// <summary>Label ids for <c>label</c> (one id) and <c>labels</c> (switch targets).</summary>
    public List<int>? Labels { get; set; }

    /// <summary>Friendly type name (Cecil full-name syntax) for <c>type</c>, <c>local</c> and member declaring types.</summary>
    public string? Type { get; set; }

    /// <summary>Simple assembly name hint for <see cref="Type"/>.</summary>
    public string? Assembly { get; set; }

    /// <summary>Member name for <c>method</c>/<c>field</c> operands.</summary>
    public string? Name { get; set; }

    public string? ReturnType { get; set; }

    public string? FieldType { get; set; }

    public List<string>? Parameters { get; set; }

    public List<string>? GenericArguments { get; set; }

    /// <summary>Simple name of the assembly that declares the member (metadata-token cross-check).</summary>
    public string? Module { get; set; }

    /// <summary>Metadata token of the member definition (overload resolution tie-breaker).</summary>
    public int? Token { get; set; }
}

public sealed class TranspilerBlock
{
    public string Type { get; set; } = "";

    public string? CatchType { get; set; }

    public string? CatchAssembly { get; set; }
}
