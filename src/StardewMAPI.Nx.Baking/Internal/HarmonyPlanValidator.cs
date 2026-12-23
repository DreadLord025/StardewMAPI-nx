using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace StardewMAPI.Nx.Baking.Internal;

/// <summary>Outcome of validating and normalizing a Harmony patch plan.</summary>
/// <param name="NormalizedJson">The normalized registry-shaped JSON array (no trailing newline), or <c>null</c> when no plan was supplied or validation failed.</param>
/// <param name="EntryCount">The number of plan entries.</param>
/// <param name="HasPlan">Whether a plan file was supplied and validated.</param>
/// <param name="Success">Whether validation succeeded.</param>
internal sealed record HarmonyPlanValidationResult(string? NormalizedJson, int EntryCount, bool HasPlan, bool Success);

/// <summary>
/// Validates a Patcher v2 <c>patch-plan.json</c> against the SMAPI no-JIT <c>HarmonyPlanRegistry.LoadFromJson</c>
/// shape and normalizes it to the registry-shaped JSON array (entries only).
/// Accepts a top-level entry array or a plan object with an <c>entries</c> array (case-insensitive keys,
/// PascalCase or camelCase, string or numeric enum values).
/// </summary>
internal static class HarmonyPlanValidator
{
    private static readonly JsonDocumentOptions DocumentOptions = new()
    {
        CommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    public static HarmonyPlanValidationResult Process(string? path, List<BakingDiagnostic> diagnostics)
    {
        if (string.IsNullOrWhiteSpace(path))
            return new HarmonyPlanValidationResult(null, 0, HasPlan: false, Success: true);

        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(path);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            diagnostics.Add(Error("HARMONY_PLAN_INVALID_PATH", $"Patch plan path '{path}' is invalid: {ex.Message}"));
            return new HarmonyPlanValidationResult(null, 0, HasPlan: true, Success: false);
        }

        if (!File.Exists(fullPath))
        {
            diagnostics.Add(Error("HARMONY_PLAN_NOT_FOUND", $"Patch plan file was not found at '{fullPath}'."));
            return new HarmonyPlanValidationResult(null, 0, HasPlan: true, Success: false);
        }

        string json;
        try
        {
            json = File.ReadAllText(fullPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            diagnostics.Add(Error("HARMONY_PLAN_READ_FAILED", $"Could not read patch plan '{fullPath}': {ex.Message}"));
            return new HarmonyPlanValidationResult(null, 0, HasPlan: true, Success: false);
        }

        return Validate(json, diagnostics);
    }


    /// <summary>
    /// Collect patch methods that were actually applied (status "applied") from a patch plan,
    /// grouped by mod id. Baking uses them to publicize non-public patch methods before AOT so
    /// injected cross-assembly calls (for example SpaceCore's SaveGamePatcher before the JSON
    /// SaveSerializer) do not fail with MethodAccessException at runtime.
    /// </summary>
    public static Dictionary<string, List<(string TypeName, string MethodName)>> CollectAppliedPatchMethods(string? path, List<BakingDiagnostic> diagnostics)
    {
        var result = new Dictionary<string, List<(string TypeName, string MethodName)>>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            return result;
        try
        {
            using JsonDocument document = JsonDocument.Parse(File.ReadAllText(path), DocumentOptions);
            if (document.RootElement.ValueKind != JsonValueKind.Array)
                return result;
            foreach (JsonElement entry in document.RootElement.EnumerateArray())
            {
                if (entry.ValueKind != JsonValueKind.Object)
                    continue;
                if (!TryGetPropertyIgnoreCase(entry, "status", out JsonElement status) || status.ValueKind != JsonValueKind.String ||
                    !string.Equals(status.GetString(), "applied", StringComparison.OrdinalIgnoreCase))
                    continue;
                if (!TryGetPropertyIgnoreCase(entry, "modId", out JsonElement modIdEl) || modIdEl.ValueKind != JsonValueKind.String)
                    continue;
                if (!TryGetPropertyIgnoreCase(entry, "patchMethod", out JsonElement methodEl) || methodEl.ValueKind != JsonValueKind.String)
                    continue;
                string? modId = modIdEl.GetString();
                string? patchMethod = methodEl.GetString();
                if (string.IsNullOrWhiteSpace(modId) || string.IsNullOrWhiteSpace(patchMethod))
                    continue;
                int sep = patchMethod.LastIndexOf(':');
                if (sep <= 0 || sep + 1 >= patchMethod.Length)
                    continue;
                string typeName = patchMethod.Substring(0, sep).TrimEnd(':');
                string methodName = patchMethod.Substring(sep + 1).Trim();
                if (typeName.Length == 0 || methodName.Length == 0)
                    continue;
                if (!result.TryGetValue(modId, out List<(string TypeName, string MethodName)>? list))
                    result[modId] = list = new List<(string, string)>();
                list.Add((typeName, methodName));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            diagnostics.Add(new BakingDiagnostic
            {
                Severity = BakingSeverity.Warning,
                Code = "PATCH_PLAN_READ_FAILED",
                Message = $"Could not read patch plan '{path}' for patch-method publicization: {ex.Message}",
            });
        }
        return result;
    }

    public static HarmonyPlanValidationResult Validate(string json, List<BakingDiagnostic> diagnostics)
    {
        ArgumentNullException.ThrowIfNull(diagnostics);

        if (string.IsNullOrWhiteSpace(json))
        {
            diagnostics.Add(Error("HARMONY_PLAN_INVALID", "Patch plan JSON is empty."));
            return new HarmonyPlanValidationResult(null, 0, HasPlan: true, Success: false);
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json, DocumentOptions);
        }
        catch (JsonException ex)
        {
            diagnostics.Add(Error("HARMONY_PLAN_INVALID", $"Patch plan is not valid JSON: {ex.Message}"));
            return new HarmonyPlanValidationResult(null, 0, HasPlan: true, Success: false);
        }

        using (document)
        {
            JsonElement root = document.RootElement;
            JsonElement entries;
            if (root.ValueKind == JsonValueKind.Array)
            {
                entries = root;
            }
            else if (root.ValueKind == JsonValueKind.Object)
            {
                if (!TryGetPropertyIgnoreCase(root, "entries", out entries) || entries.ValueKind != JsonValueKind.Array)
                {
                    diagnostics.Add(Error(
                        "HARMONY_PLAN_INVALID",
                        "Patch plan must be a JSON array of entries or an object with an 'entries' array."));
                    return new HarmonyPlanValidationResult(null, 0, HasPlan: true, Success: false);
                }
            }
            else
            {
                diagnostics.Add(Error(
                    "HARMONY_PLAN_INVALID",
                    "Patch plan root must be a JSON array of entries or an object with an 'entries' array."));
                return new HarmonyPlanValidationResult(null, 0, HasPlan: true, Success: false);
            }

            int index = 0;
            foreach (JsonElement entry in entries.EnumerateArray())
            {
                ValidateEntry(entry, index, diagnostics);
                index++;
            }

            if (index > 0 && diagnostics.Any(diagnostic => diagnostic.Severity == BakingSeverity.Error && diagnostic.Code == "HARMONY_PLAN_INVALID"))
                return new HarmonyPlanValidationResult(null, index, HasPlan: true, Success: false);

            if (HasPlanErrors(diagnostics))
                return new HarmonyPlanValidationResult(null, index, HasPlan: true, Success: false);

            string normalized = Normalize(entries);
            return new HarmonyPlanValidationResult(normalized, index, HasPlan: true, Success: true);
        }
    }

    private static bool HasPlanErrors(List<BakingDiagnostic> diagnostics)
        => diagnostics.Any(diagnostic =>
            diagnostic.Severity == BakingSeverity.Error
            && diagnostic.Code.StartsWith("HARMONY_PLAN_", StringComparison.Ordinal));

    private static void ValidateEntry(JsonElement entry, int index, List<BakingDiagnostic> diagnostics)
    {
        if (entry.ValueKind != JsonValueKind.Object)
        {
            diagnostics.Add(Error("HARMONY_PLAN_INVALID", $"Patch plan entry[{index}] must be a JSON object."));
            return;
        }

        foreach (JsonProperty property in entry.EnumerateObject())
        {
            string name = property.Name;
            JsonElement value = property.Value;

            if (name.Equals("modId", StringComparison.OrdinalIgnoreCase)
                || name.Equals("owner", StringComparison.OrdinalIgnoreCase)
                || name.Equals("target", StringComparison.OrdinalIgnoreCase)
                || name.Equals("targetAssembly", StringComparison.OrdinalIgnoreCase)
                || name.Equals("patchMethod", StringComparison.OrdinalIgnoreCase)
                || name.Equals("category", StringComparison.OrdinalIgnoreCase)
                || name.Equals("discovery", StringComparison.OrdinalIgnoreCase)
                || name.Equals("reason", StringComparison.OrdinalIgnoreCase))
            {
                if (value.ValueKind is not (JsonValueKind.String or JsonValueKind.Null))
                    diagnostics.Add(Error("HARMONY_PLAN_INVALID", $"Patch plan entry[{index}].{name} must be a string."));
            }
            else if (name.Equals("kind", StringComparison.OrdinalIgnoreCase))
            {
                if (!IsValidKind(value))
                {
                    diagnostics.Add(Error(
                        "HARMONY_PLAN_INVALID",
                        $"Patch plan entry[{index}].kind must be prefix, postfix, transpiler or finalizer (string or 0-3)."));
                }
            }
            else if (name.Equals("status", StringComparison.OrdinalIgnoreCase))
            {
                if (!IsValidStatus(value))
                {
                    diagnostics.Add(Error(
                        "HARMONY_PLAN_INVALID",
                        $"Patch plan entry[{index}].status must be applied, skipped or unsupported (string or 0-2)."));
                }
            }
            else if (name.Equals("priority", StringComparison.OrdinalIgnoreCase))
            {
                if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt32(out _))
                    diagnostics.Add(Error("HARMONY_PLAN_INVALID", $"Patch plan entry[{index}].priority must be an integer."));
            }
            else if (name.Equals("before", StringComparison.OrdinalIgnoreCase) || name.Equals("after", StringComparison.OrdinalIgnoreCase))
            {
                if (value.ValueKind != JsonValueKind.Array || value.EnumerateArray().Any(item => item.ValueKind != JsonValueKind.String))
                    diagnostics.Add(Error("HARMONY_PLAN_INVALID", $"Patch plan entry[{index}].{name} must be an array of strings."));
            }

            // Unknown fields (including Patcher diagnostic fields such as targetType/targetMethod/arguments) are ignored,
            // matching HarmonyPlanRegistry's Json.NET behavior.
        }
    }

    private static bool IsValidKind(JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.String)
        {
            string? text = value.GetString();
            return text is not null
                && (text.Equals("prefix", StringComparison.OrdinalIgnoreCase)
                    || text.Equals("postfix", StringComparison.OrdinalIgnoreCase)
                    || text.Equals("transpiler", StringComparison.OrdinalIgnoreCase)
                    || text.Equals("finalizer", StringComparison.OrdinalIgnoreCase));
        }

        return value.ValueKind == JsonValueKind.Number
            && value.TryGetInt32(out int number)
            && number is >= 0 and <= 3;
    }

    private static bool IsValidStatus(JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.String)
        {
            string? text = value.GetString();
            return text is not null
                && (text.Equals("applied", StringComparison.OrdinalIgnoreCase)
                    || text.Equals("skipped", StringComparison.OrdinalIgnoreCase)
                    || text.Equals("unsupported", StringComparison.OrdinalIgnoreCase));
        }

        return value.ValueKind == JsonValueKind.Number
            && value.TryGetInt32(out int number)
            && number is >= 0 and <= 2;
    }

    /// <summary>
    /// Writes the entries array with canonical type names: Mono.Cecil formats nested types with
    /// <c>/</c> (<c>Ns.Outer/Inner</c>) while the no-JIT 0Harmony facade formats reflection names
    /// with <c>+</c> (<c>Ns.Outer+Inner</c>), so plan <c>target</c>, <c>patchMethod</c>,
    /// <c>targetType</c> and <c>targetParameters</c> values are normalized to the reflection form.
    /// Other fields (including unknown diagnostic fields) are copied verbatim.
    /// </summary>
    private static string Normalize(JsonElement entries)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions
        {
            Indented = true,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        }))
        {
            writer.WriteStartArray();
            foreach (JsonElement entry in entries.EnumerateArray())
                WriteCanonicalEntry(writer, entry);
            writer.WriteEndArray();
        }

        return Encoding.UTF8.GetString(stream.ToArray()).Replace("\r\n", "\n", StringComparison.Ordinal);
    }

    private static void WriteCanonicalEntry(Utf8JsonWriter writer, JsonElement entry)
    {
        if (entry.ValueKind != JsonValueKind.Object)
        {
            entry.WriteTo(writer);
            return;
        }

        writer.WriteStartObject();
        foreach (JsonProperty property in entry.EnumerateObject())
        {
            writer.WritePropertyName(property.Name);
            JsonElement value = property.Value;
            if (IsTypeNameField(property.Name))
            {
                if (value.ValueKind == JsonValueKind.String)
                    writer.WriteStringValue(CanonicalizeName(value.GetString()));
                else
                    value.WriteTo(writer);
            }
            else if (property.Name.Equals("targetParameters", StringComparison.OrdinalIgnoreCase) && value.ValueKind == JsonValueKind.Array)
            {
                writer.WriteStartArray();
                foreach (JsonElement parameter in value.EnumerateArray())
                {
                    if (parameter.ValueKind == JsonValueKind.String)
                        writer.WriteStringValue(CanonicalizeName(parameter.GetString()));
                    else
                        parameter.WriteTo(writer);
                }

                writer.WriteEndArray();
            }
            else
            {
                value.WriteTo(writer);
            }
        }

        writer.WriteEndObject();
    }

    private static bool IsTypeNameField(string name) =>
        name.Equals("target", StringComparison.OrdinalIgnoreCase)
        || name.Equals("patchMethod", StringComparison.OrdinalIgnoreCase)
        || name.Equals("targetType", StringComparison.OrdinalIgnoreCase);

    private static string CanonicalizeName(string? value) =>
        value is null ? "" : value.Replace('/', '+');

    private static bool TryGetPropertyIgnoreCase(JsonElement obj, string name, out JsonElement value)
    {
        foreach (JsonProperty property in obj.EnumerateObject())
        {
            if (property.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
            {
                value = property.Value;
                return true;
            }
        }

        value = default;
        return false;
    }

    private static BakingDiagnostic Error(string code, string message) => new()
    {
        Severity = BakingSeverity.Error,
        Code = code,
        Message = message,
    };
}

