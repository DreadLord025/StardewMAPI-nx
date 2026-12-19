using System.Text.Json.Serialization;

namespace StardewMAPI.Nx.Packaging;

/// <summary>Graphics backend selected for the ported game runtime.</summary>
public enum Renderer
{
    /// <summary>MonoGame DesktopVK over Mesa NVK (default).</summary>
    [JsonStringEnumMemberName("vulkan")]
    Vulkan,

    /// <summary>OpenGL/GLES fallback for bring-up and debugging.</summary>
    [JsonStringEnumMemberName("opengl")]
    OpenGl,
}

/// <summary>Execution state of a stage in a <see cref="BuildPlan"/>.</summary>
public enum BuildStageStatus
{
    [JsonStringEnumMemberName("pending")]
    Pending,

    [JsonStringEnumMemberName("skipped")]
    Skipped,

    [JsonStringEnumMemberName("done")]
    Done,

    [JsonStringEnumMemberName("failed")]
    Failed,
}

/// <summary>Canonical wire names for <see cref="Renderer"/>.</summary>
public static class RendererNames
{
    public static string ToWire(Renderer renderer) => renderer switch
    {
        Renderer.Vulkan => "vulkan",
        Renderer.OpenGl => "opengl",
        _ => throw new ArgumentOutOfRangeException(nameof(renderer), renderer, "Unknown renderer."),
    };

    public static bool TryParse(string? value, out Renderer renderer)
    {
        if (string.Equals(value, "vulkan", StringComparison.OrdinalIgnoreCase))
        {
            renderer = Renderer.Vulkan;
            return true;
        }

        if (string.Equals(value, "opengl", StringComparison.OrdinalIgnoreCase))
        {
            renderer = Renderer.OpenGl;
            return true;
        }

        renderer = Renderer.Vulkan;
        return false;
    }
}
