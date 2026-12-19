using System.Buffers;
using System.Text.Json;

namespace StardewMAPI.Nx.Packaging;

/// <summary>
/// Deterministic hash of the critical fields of a <see cref="BuildPlan"/>.
/// <para>
/// The hash is computed over canonical, key-sorted JSON containing: schema version,
/// tool version, game path/version, renderer, sorted mod roots, ordered mods,
/// sorted selected plug-ins and ordered stage definitions. Non-critical fields
/// (timestamps, stage status, warnings, errors and the output directory) are excluded
/// so that a dry-run plan and the corresponding real build hash identically.
/// </para>
/// </summary>
public static class PlanHash
{
    /// <summary>Compute the lowercase hexadecimal SHA-256 plan hash.</summary>
    public static string Compute(BuildPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);

        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = false }))
        {
            writer.WriteStartObject();

            // Keys are emitted in ordinal-sorted order.
            writer.WritePropertyName("game");
            writer.WriteStartObject();
            writer.WriteString("path", NormalizePath(plan.Game.Path));
            writer.WriteString("version", plan.Game.Version);
            writer.WriteEndObject();

            WriteSortedStrings(writer, "modRoots", plan.ModRoots.Select(NormalizePath));

            writer.WritePropertyName("mods");
            writer.WriteStartArray();
            foreach (var mod in plan.Mods)
            {
                writer.WriteStartObject();
                writer.WriteBoolean("contentPack", mod.ContentPack);
                WriteNullableString(writer, "dll", mod.Dll is null ? null : NormalizePath(mod.Dll));
                writer.WriteString("id", mod.Id);
                writer.WriteString("name", mod.Name);
                writer.WriteString("version", mod.Version);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();

            writer.WriteString("renderer", RendererNames.ToWire(plan.Renderer));
            writer.WriteNumber("schemaVersion", plan.SchemaVersion);

            WriteSortedStrings(writer, "selectedPlugins", plan.SelectedPlugins);

            writer.WritePropertyName("stages");
            writer.WriteStartArray();
            foreach (var stage in plan.Stages)
            {
                writer.WriteStartObject();
                WriteNullableString(writer, "command", stage.Command);
                writer.WriteString("description", stage.Description);
                writer.WriteString("id", stage.Id);
                WriteSortedStrings(writer, "inputs", stage.Inputs.Select(NormalizePath));
                writer.WriteString("name", stage.Name);
                WriteSortedStrings(writer, "outputs", stage.Outputs.Select(NormalizePath));
                WriteNullableString(writer, "scriptHint", stage.ScriptHint);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();

            writer.WriteString("toolVersion", plan.ToolVersion);
            writer.WriteEndObject();
        }

        return Sha256Util.ComputeHash(buffer.WrittenSpan);
    }

    private static void WriteSortedStrings(Utf8JsonWriter writer, string propertyName, IEnumerable<string> values)
    {
        var sorted = values.OrderBy(value => value, StringComparer.Ordinal);
        writer.WritePropertyName(propertyName);
        writer.WriteStartArray();
        foreach (var value in sorted)
        {
            writer.WriteStringValue(value);
        }

        writer.WriteEndArray();
    }

    private static void WriteNullableString(Utf8JsonWriter writer, string propertyName, string? value)
    {
        if (value is null)
        {
            writer.WriteNull(propertyName);
        }
        else
        {
            writer.WriteString(propertyName, value);
        }
    }

    private static string NormalizePath(string? path)
    {
        if (string.IsNullOrEmpty(path))
        {
            return "";
        }

        var normalized = path.Replace('\\', '/');
        while (normalized.Length > 1
               && normalized.EndsWith('/')
               && !(normalized.Length == 3 && normalized[1] == ':'))
        {
            normalized = normalized[..^1];
        }

        return normalized;
    }
}
