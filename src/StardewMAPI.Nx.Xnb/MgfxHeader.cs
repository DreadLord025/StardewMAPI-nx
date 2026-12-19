namespace StardewMAPI.Nx.Xnb;

/// <summary>MonoGame MGFX effect profile identifiers and format versions.</summary>
public static class MgfxProfile
{
    /// <summary>OpenGL / GLSL profile (MonoGame DesktopGL); format id 0.</summary>
    public const int OpenGL = 0;

    /// <summary>DirectX 11 profile; format id 1.</summary>
    public const int DirectX11 = 1;

    /// <summary>DirectX 12 profile; format id 2.</summary>
    public const int DirectX12 = 2;

    /// <summary>Vulkan profile (MonoGame DesktopVK); format id 80.</summary>
    public const int Vulkan = 80;

    /// <summary>Oldest MGFX version MonoGame 3.8.6.1's Effect reader accepts (MGFXMinVersion).</summary>
    public const int MonoGame3861MinVersion = 10;

    /// <summary>Newest MGFX version MonoGame 3.8.6.1's Effect reader accepts (MGFXVersion).</summary>
    public const int MonoGame3861MaxVersion = 11;

    /// <summary>Returns a friendly profile name for an MGFX profile id.</summary>
    public static string GetName(int profileId) => profileId switch
    {
        OpenGL => "OpenGL",
        DirectX11 => "DirectX_11",
        DirectX12 => "DirectX_12",
        Vulkan => "Vulkan",
        _ => $"Unknown ({profileId})",
    };
}

/// <summary>
/// Header of the MGFX effect payload embedded in an <c>EffectReader</c> XNB entry. MonoGame's
/// <c>Effect</c> reader reads: 4-byte <c>MGFX</c> signature, version byte, profile byte and
/// 4-byte effect key (10 bytes), then the effect body.
/// </summary>
public sealed record MgfxHeader
{
    /// <summary>Size in bytes declared by the EffectReader (the int32 before the MGFX data).</summary>
    public required int DataSize { get; init; }

    /// <summary>Raw 4-byte signature rendered as ASCII (<c>MGFX</c> for a valid effect).</summary>
    public required string Signature { get; init; }

    /// <summary>True when the signature is <c>MGFX</c>.</summary>
    public bool HasSignature => Signature == "MGFX";

    /// <summary>MGFX format version byte (MonoGame 3.8.0 writes 9; MonoGame 3.8.6.1 writes 11 and accepts 10..11).</summary>
    public required int Version { get; init; }

    /// <summary>MGFX shader profile id byte (0 OpenGL, 1 DirectX_11, 2 DirectX_12, 80 Vulkan).</summary>
    public required int ProfileId { get; init; }

    /// <summary>Friendly shader profile name.</summary>
    public string ProfileName => MgfxProfile.GetName(ProfileId);

    /// <summary>4-byte effect key used by MonoGame's effect cache.</summary>
    public required int EffectKey { get; init; }

    /// <summary>True when this header was built for the Vulkan profile (id 80).</summary>
    public bool IsVulkanProfile => ProfileId == MgfxProfile.Vulkan;

    /// <summary>
    /// True when MonoGame 3.8.6.1's <c>Effect.ReadHeader</c> version check accepts this file
    /// (MGFX version 10 or 11).
    /// </summary>
    public bool IsVersionAcceptedByMonoGame3861 => Version is >= MgfxProfile.MonoGame3861MinVersion and <= MgfxProfile.MonoGame3861MaxVersion;

    /// <summary>
    /// True when the MonoGame 3.8.6.1 DesktopVK loader (Vulkan profile id 80, MGFX version 10..11)
    /// would accept this payload without rebuilding.
    /// </summary>
    public bool IsLoadableByDesktopVk3861 => HasSignature && IsVulkanProfile && IsVersionAcceptedByMonoGame3861;
}
